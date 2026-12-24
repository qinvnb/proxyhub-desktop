using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    // Mihomo applies the public routing rules. Only a selected tunnel receives the byte stream.
    sealed partial class SmartRoute : IDisposable {
        internal readonly string AuthToken=GenerateToken();
        const int Chunk=65536;
        static readonly System.ServiceModel.Channels.BufferManager buffers=
            System.ServiceModel.Channels.BufferManager.CreateBufferManager(256*Chunk,Chunk);
        sealed class Decision {
            public IPAddress Address;
            public DateTime Until;
        }
        readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
        readonly ConcurrentDictionary<string,Decision> cache=new ConcurrentDictionary<string,Decision>();
        readonly ConcurrentDictionary<TcpClient,byte> clients=new ConcurrentDictionary<TcpClient,byte>();
        readonly ConcurrentDictionary<TcpClient,Tuple<string,int>> exits=new ConcurrentDictionary<TcpClient,Tuple<string,int>>();
        internal Dictionary<string,HashSet<int>> ActiveExits() {
            var result=new Dictionary<string,HashSet<int>>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in exits.Values) {
                HashSet<int> ports;
                if(!result.TryGetValue(entry.Item1,out ports))result[entry.Item1]=ports=new HashSet<int>();
                ports.Add(entry.Item2);
            }
            return result;
        }
        readonly SemaphoreSlim[] locks=Enumerable.Range(0,64).Select(i=>new SemaphoreSlim(1,1)).ToArray();
        readonly SemaphoreSlim capacity=new SemaphoreSlim(384,384);
        volatile Settings config;
        volatile int[] order={0,1,2};
        volatile bool stopped;
        long directBytes, directCount, proxyCount, cacheHits, attempts;
        int generation;
        internal int CoreId;
        internal Func<string,Task<IPAddress[]>> Resolve=Dns.GetHostAddressesAsync;
        internal Func<DateTime> Now=()=>DateTime.UtcNow;
        DateTime nextCleanup;
        internal int Port {get;private set;}
        internal readonly ServiceBook Book;
        public SmartRoute(Settings settings,string historyFolder=null) {
            Book=new ServiceBook(settings,historyFolder);
#if !PROXYHUB_TESTS
            Book.Probe=CheckServiceEndpoint;
#endif
            config=settings.Copy();
            listener.ExclusiveAddressUse=true;
            listener.Start(128);
            Port=((IPEndPoint)listener.LocalEndpoint).Port;
            NetworkChange.NetworkAddressChanged+=NetworkChanged;
            Track(Accept);
        }
        static string GenerateToken() {
            var raw=new byte[16];
            using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(raw);
            var sb=new StringBuilder(32);
            foreach(byte b in raw) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
        static bool FixedTimeEquals(string a, string b) {
            if(a==null || b==null || a.Length!=b.Length) return false;
            int diff=0;
            for(int i=0;i<a.Length;i++) diff|=(a[i]^b[i]);
            return diff==0;
        }
        static bool ParseRouteUser(string user, out bool tryDirect, out int preferred,out int service) {
            tryDirect=false; preferred=-1;service=-1;
            if(user.Length==2 && user[0]=='s' && user[1]>='0' && user[1]<'0'+Services.Names.Length) {
                service=user[1]-'0';return true;
            }
            if(user=="auto") { tryDirect=true; return true; }
            if(user=="fast") return true;
            if(user=="p0") { preferred=0; return true; }
            if(user=="p1") { preferred=1; return true; }
            if(user=="p2") { preferred=2; return true; }
            return false;
        }
        // Only the accept loop and its descendants can start work that uses these semaphores.
        int workers,disposed;
        internal static void Observe(Task task) {
            if(!task.IsCompleted)task.ContinueWith(t=>{var ignored=t.Exception;},CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            else if(task.IsFaulted){var ignored=task.Exception;}
        }
        void Track(Func<Task> work) {
            Interlocked.Increment(ref workers);
            work().ContinueWith(t=>{
                if(t.IsFaulted){var ignored=t.Exception;}
                if(Interlocked.Decrement(ref workers)==0) {
                    foreach(var gate in locks)gate.Dispose();
                    capacity.Dispose();
                }
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
        async Task Accept() {
            while(!stopped) {
                try {
                    var client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if(stopped || !capacity.Wait(0)){client.Close();continue;}
                    clients.TryAdd(client,0);
                    Track(()=>Handle(client));
                    continue;
                } catch(ObjectDisposedException){return;}
                catch(SocketException){}
                catch(InvalidOperationException){return;}
                if(!stopped) await Task.Delay(200).ConfigureAwait(false);
            }
        }
        static async Task<byte[]> Read(Stream s,int n) {
            byte[] b=new byte[n];
            for(int pos=0;pos<n;) {
                int got=await s.ReadAsync(b,pos,n-pos).ConfigureAwait(false);
                if(got==0) throw new EndOfStreamException();
                pos+=got;
            }
            return b;
        }
        static Task Write(Stream s,byte[] b) {return s.WriteAsync(b,0,b.Length);}
        static async Task<byte[]> Address(Stream s,byte kind) {
            int len=kind==1?4:kind==4?16:kind==3?(await Read(s,1).ConfigureAwait(false))[0]:0;
            if(len==0) throw new IOException();
            return await Read(s,len).ConfigureAwait(false);
        }
        async Task Handle(TcpClient source) {
            TcpClient target=null;
            bool ready=false;
            FirstResponse firstResponse=null;
            try {
                if(stopped || !Peer.IsCore(source,CoreId)) return;
                source.NoDelay=true;
                var input=source.GetStream();
                bool tryDirect,direct;
                int preferred,service;
                string host;
                int port;
                int index;
                using(var deadline=new Timer(_=>source.Close(),null,18000,Timeout.Infinite)) {
                    var greeting=await Read(input,2).ConfigureAwait(false);
                    if(greeting[0]!=5) return;
                    var methods=await Read(input,greeting[1]).ConfigureAwait(false);
                    if(!methods.Contains((byte)2)) return;
                    await Write(input,new byte[]{5,2}).ConfigureAwait(false);
                    var authHead=await Read(input,2).ConfigureAwait(false);
                    if(authHead[0]!=1) return;
                    var userBytes=authHead[1]>0?await Read(input,authHead[1]).ConfigureAwait(false):new byte[0];
                    var passLen=await Read(input,1).ConfigureAwait(false);
                    var passBytes=passLen[0]>0?await Read(input,passLen[0]).ConfigureAwait(false):new byte[0];
                    string user=Encoding.ASCII.GetString(userBytes);
                    string pass=Encoding.ASCII.GetString(passBytes);
                    if(!FixedTimeEquals(pass,AuthToken) || !ParseRouteUser(user,out tryDirect,out preferred,out service)) {
                        await Write(input,new byte[]{1,1}).ConfigureAwait(false);
                        return;
                    }
                    await Write(input,new byte[]{1,0}).ConfigureAwait(false);
                    var head=await Read(input,4).ConfigureAwait(false);
                    if(head[0]!=5 || head[1]!=1 || head[2]!=0)return;
                    byte[] addr=await Address(input,head[3]).ConfigureAwait(false);
                    host=head[3]==3?Encoding.ASCII.GetString(addr).TrimEnd('.').ToLowerInvariant():new IPAddress(addr).ToString();
                    var bytes=await Read(input,2).ConfigureAwait(false);
                    port=bytes[0]*256+bytes[1];
                    if(port==0 || host.Length==0 || host.Length>253 || Uri.CheckHostName(host)==UriHostNameType.Unknown ||
                        host.Any(c=>c<=32 || c>=127))return;
                    int rev=generation;
                    Settings cfg=config;
                    if(tryDirect && !cfg.UseSmart)return;
                    var winner=service>=0?await ServiceTunnel(host,port,cfg,service).ConfigureAwait(false):
                        await SelectTunnel(host,port,cfg,tryDirect,preferred).ConfigureAwait(false);
                    target=winner.Client;
                    index=winner.Index;
                    direct=index<0;
                    if(stopped)throw new IOException();
                    string adapter=service>=0?"Service"+service:tryDirect?"AutoDirect":
                        preferred<0?"FailoverFast":"Failover"+Settings.Names[preferred];
                    exits[source]=Tuple.Create(adapter+"|"+host+":"+port,direct ? 0 : cfg.Ports[index]);
                    target.NoDelay=true;
                    await Write(input,new byte[]{5,0,0,1,0,0,0,0,0,0}).ConfigureAwait(false);
                    ready=true;
                    firstResponse=new FirstResponse(delegate(bool error) {
                        if(stopped || rev!=generation)return;
                        if(service>=0) {
                            if(Services.Owns(service,host) && cfg.Ports[index]==config.Ports[index])
                                Book.Network(service,index,!error,winner.Elapsed,null,winner.Revision);
                        } else if(direct) {
                            if(error)Remember(host+"|"+port,null,rev);
                        } else if(error)TripCircuit(host,index,Now());
                        else ClearTrip(host,index);
                    });
                    if(winner.Early.Count>0) {
                        firstResponse.Receive(winner.Early.Array,winner.Early.Offset,winner.Early.Count);
                        await input.WriteAsync(winner.Early.Array,winner.Early.Offset,winner.Early.Count).ConfigureAwait(false);
                    }
                }
                if(direct)Interlocked.Increment(ref directCount);
                else if(tryDirect)Interlocked.Increment(ref proxyCount);
                var remote=target.GetStream();
                // Application data flows only after the choice is final. No replay on any failure.
                var up=Pump(input,remote,target,direct,firstResponse,true);
                var down=Pump(remote,input,source,direct,firstResponse,false);
                var first=await Task.WhenAny(up,down).ConfigureAwait(false);
                if(first==up && !first.IsFaulted) await Task.WhenAny(down,Task.Delay(30000)).ConfigureAwait(false);
                target.Close();source.Close();
                await Task.WhenAll(up,down).ConfigureAwait(false);
            } catch(Exception) {
                if(!ready) try {SendFailure(source);} catch(Exception) {}
            } finally {
                if(firstResponse!=null)firstResponse.Dispose();
                if(target!=null)target.Close();
                Tuple<string,int> removed;exits.TryRemove(source,out removed);
                source.Close();byte ignored;clients.TryRemove(source,out ignored);capacity.Release();
            }
        }
        static void SendFailure(TcpClient client) {
            client.SendTimeout=500;
            client.GetStream().Write(new byte[]{5,1,0,1,0,0,0,0,0,0},0,10);
        }
        async Task Pump(Stream from,Stream to,TcpClient receiver,bool direct,FirstResponse response,bool uploading) {
            var buf=buffers.TakeBuffer(Chunk);
            bool reading=false;
            try {
                while(!stopped) {
                    reading=true;
                    int n=await from.ReadAsync(buf,0,buf.Length).ConfigureAwait(false);
                    if(n==0)break;
                    reading=false;
                    if(uploading)response.Sent();
                    else response.Receive(buf,0,n);
                    await to.WriteAsync(buf,0,n).ConfigureAwait(false);
                    if(direct)Interlocked.Add(ref directBytes,n);
                }
            } finally {
                buffers.ReturnBuffer(buf);
                if(!stopped && !uploading && reading)response.End();
            }
            try {receiver.Client.Shutdown(SocketShutdown.Send);} catch(Exception){}
        }

        static async Task<T> Limit<T>(Task<T> task,int timeout) {
            using(var cts=new CancellationTokenSource()) {
                if(await Task.WhenAny(task,Task.Delay(timeout,cts.Token)).ConfigureAwait(false)!=task) {
                    Observe(task);throw new TimeoutException();
                }
                cts.Cancel();
                return await task.ConfigureAwait(false);
            }
        }
        static async Task<TcpClient> Dial(IPAddress address,int port,int timeout) {
            var tcp=new TcpClient(address.AddressFamily);
            try {
                using(var t=new Timer(_=>tcp.Close(),null,timeout,Timeout.Infinite))
                    await tcp.ConnectAsync(address,port).ConfigureAwait(false);
                return tcp;
            } catch {tcp.Close();throw;}
        }
        async Task<IPAddress> Probe(string host,int port,int timeout,Settings cfg) {
            IPAddress literal;
            bool numeric=IPAddress.TryParse(host,out literal);
            var ips=numeric?new[]{literal}:await Resolve(host).ConfigureAwait(false);
            var ip=ips.FirstOrDefault(x=>x.AddressFamily==AddressFamily.InterNetwork)??ips.FirstOrDefault();
            if(ip==null || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast))return null;
            if(IPAddress.IsLoopback(ip) && (port==Port || port==cfg.Port || cfg.Ports.Contains(port)))
                throw new InvalidOperationException("本机端口循环");
            if(port==443 || port==8443) {
                // Independent TLS handshake with normal certificate validation. Never replay
                // application data or terminate the application's own TLS session.
                using(var test=await Dial(ip,port,timeout).ConfigureAwait(false))
                using(var timer=new Timer(_=>test.Close(),null,timeout,Timeout.Infinite))
                using(var tls=new SslStream(test.GetStream(),false)) {
                    await tls.AuthenticateAsClientAsync(host,null,SslProtocols.None,false).ConfigureAwait(false);
                    if(!tls.IsAuthenticated)return null;
                }
            }
            return ip;
        }
        async Task<TcpClient> ChooseDirect(string host,int port,Settings cfg,CancellationToken cancel) {
            string key=host+"|"+port;
            Decision known;
            if(cache.TryGetValue(key,out known) && known.Until>Now())
                return await DialCached(key,known,port,cfg.DirectTimeout).ConfigureAwait(false);

            // Serialize the first probe only. Existing destinations can open sockets concurrently.
            var gate=locks[(key.GetHashCode()&Int32.MaxValue)%locks.Length];
            if(!await gate.WaitAsync(cfg.DirectTimeout+500).ConfigureAwait(false))return null;
            try {
                if(!cache.TryGetValue(key,out known) || known.Until<=Now()) {
                    int revision=generation;
                    Interlocked.Increment(ref attempts);
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    TcpClient connection=null;
                    IPAddress ip=null;
                    try {
                        ip=await Limit(Probe(host,port,cfg.DirectTimeout,cfg),cfg.DirectTimeout).ConfigureAwait(false);
                        int remaining=cfg.DirectTimeout-(int)clock.ElapsedMilliseconds;
                        if(ip!=null && !stopped && !cancel.IsCancellationRequested && remaining>0)connection=await Dial(ip,port,remaining).ConfigureAwait(false);
                    } catch(InvalidOperationException){throw;}
                    catch(Exception) {connection=null;}
                    if(!cancel.IsCancellationRequested)Remember(key,connection==null?null:ip,revision);
                    return connection;
                }
            } finally {gate.Release();}
            return await DialCached(key,known,port,cfg.DirectTimeout).ConfigureAwait(false);
        }
        // Writers serialize admission only. Readers and established sockets never wait for trimming.
        static void MakeRoom<T>(ConcurrentDictionary<string,T> table,int limit,string key,DateTime now,Func<T,DateTime> expiry) {
            if(table.ContainsKey(key) || table.Count<limit)return;
            var entries=(ICollection<KeyValuePair<string,T>>)table;
            foreach(var pair in table)if(expiry(pair.Value)<=now)entries.Remove(pair);
            if(table.Count<limit)return;
            foreach(var pair in table.OrderBy(p=>expiry(p.Value)).Take(limit/4))entries.Remove(pair);
        }
        void Remember(string key,IPAddress address,int revision) {
            lock(cache) {
                if(stopped || generation!=revision)return;
                var now=Now();
                MakeRoom(cache,2048,key,now,x=>x.Until);
                cache[key]=new Decision {Address=address,Until=now.AddMinutes(address==null?2:15)};
            }
        }
        async Task<TcpClient> DialCached(string key,Decision known,int port,int timeout) {
            Interlocked.Increment(ref cacheHits);
            if(known.Address==null || stopped)return null;
            try {return await Dial(known.Address,port,timeout).ConfigureAwait(false);}
            catch(SocketException) {}
            catch(ObjectDisposedException) {}
            cache.TryUpdate(key,new Decision{Until=Now().AddMinutes(2)},known);
            return null;
        }
        // The upstream may send tunnel data in the same packet as the last header.
        internal static async Task<ArraySegment<byte>> ReadConnect(Stream stream) {
            var buf=new byte[8192];
            int end=0;
            for(int pos=0;pos<buf.Length;) {
                int n=await stream.ReadAsync(buf,pos,buf.Length-pos).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException();
                int limit=pos+n;
                for(;pos<limit;pos++) {
                    end=(end<<8)|buf[pos];
                    if(end!=0x0d0a0d0a)continue;
                    if(pos<15 || !Encoding.ASCII.GetString(buf,0,12).StartsWith("HTTP/1.",StringComparison.Ordinal)
                        || buf[8]!=' ' || buf[9]!='2' || buf[10]<'0' || buf[10]>'9' || buf[11]<'0' || buf[11]>'9')
                        throw new IOException();
                    return new ArraySegment<byte>(buf,pos+1,limit-pos-1);
                }
            }
            throw new IOException("CONNECT header too large");
        }
        async Task<Tuple<TcpClient,ArraySegment<byte>>> DialUpstream(string host,int port,Settings cfg,int i,CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            if(stopped || cfg.Ports[i]==Port || cfg.Ports[i]==cfg.Port)throw new IOException("上游端口冲突");
            TcpClient tcp=null;
            try {
                var early=new ArraySegment<byte>();
                tcp=await Dial(IPAddress.Loopback,cfg.Ports[i],500).ConfigureAwait(false);
                using(cancel.Register(()=>tcp.Close()))
                using(var timer=new Timer(_=>tcp.Close(),null,3500,Timeout.Infinite)) {
                    var stream=tcp.GetStream();
                    if(cfg.Protocols[i]=="socks5") {
                        await Write(stream,new byte[]{5,1,0}).ConfigureAwait(false);
                        var greeting=await Read(stream,2).ConfigureAwait(false);
                        if(greeting[0]!=5 || greeting[1]!=0)throw new IOException();
                        IPAddress value;
                        var b=new List<byte>{5,1,0};
                        if(IPAddress.TryParse(host,out value)) {
                            b.Add((byte)(value.AddressFamily==AddressFamily.InterNetwork?1:4));
                            b.AddRange(value.GetAddressBytes());
                        } else { b.Add(3);b.Add((byte)host.Length);b.AddRange(Encoding.ASCII.GetBytes(host)); }
                        b.Add((byte)(port>>8));b.Add((byte)port);
                        await Write(stream,b.ToArray()).ConfigureAwait(false);
                        var h=await Read(stream,4).ConfigureAwait(false);
                        if(h[0]!=5 || h[1]!=0)throw new IOException();
                        await Address(stream,h[3]).ConfigureAwait(false);
                        await Read(stream,2).ConfigureAwait(false);
                    } else {
                        string endpoint=(host.Contains(":")?"["+host+"]":host)+":"+port;
                        await Write(stream,Encoding.ASCII.GetBytes("CONNECT "+endpoint+" HTTP/1.1\r\nHost: "+endpoint+"\r\n\r\n")).ConfigureAwait(false);
                        early=await ReadConnect(stream).ConfigureAwait(false);
                    }
                }
                return Tuple.Create(tcp,early);
            } catch {if(tcp!=null)tcp.Close();throw;}
        }
        internal async Task<bool> ServiceTls(string host,Settings cfg,int index) {
            try {
                var tunnel=await DialUpstream(host,443,cfg,index,CancellationToken.None).ConfigureAwait(false);
                using(var client=tunnel.Item1)
                using(var timer=new Timer(_=>client.Close(),null,4500,Timeout.Infinite))
                using(var tls=new SslStream(client.GetStream(),false)) {
                    await tls.AuthenticateAsClientAsync(host,null,SslProtocols.None,false).ConfigureAwait(false);
                    return tls.IsAuthenticated;
                }
            } catch(Exception) {return false;}
        }
        public void Dispose() {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            stopped=true;listener.Stop();
            NetworkChange.NetworkAddressChanged-=NetworkChanged;
            foreach(var c in clients.Keys)c.Close();
            Book.Flush(true);
            Clear();
        }
    }
}
