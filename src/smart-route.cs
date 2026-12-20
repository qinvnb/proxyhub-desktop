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
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    // Only unmatched TCP streams reach this adapter. Mihomo owns the public entry and
    // enforces explicit routing rules before it delegates a connection here.
    sealed class SmartRoute : IDisposable {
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
        internal Dictionary<string,int> ActiveExits() {
            var result=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(var pair in exits.Values) {
                int previous;
                result[pair.Item1]=result.TryGetValue(pair.Item1,out previous) && previous!=pair.Item2 ? -1 : pair.Item2;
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
        public SmartRoute(Settings settings) {
            config=settings.Copy();
            listener.ExclusiveAddressUse=true;
            listener.Start(128);
            Port=((IPEndPoint)listener.LocalEndpoint).Port;
            NetworkChange.NetworkAddressChanged+=NetworkChanged;
            Accept();
        }
        void NetworkChanged(object sender,EventArgs args){ Clear(); }
        internal void Clear() { Interlocked.Increment(ref generation);cache.Clear(); }
        internal void Configure(Settings next) {
            config=next.Copy();
            Clear();
        }
        internal void Update(State s) {
            DateTime now=Now();
            if(now>=nextCleanup) {
                nextCleanup=now.AddSeconds(30);
                foreach(var entry in cache)
                    if(entry.Value.Until<=now)((ICollection<KeyValuePair<string,Decision>>)cache).Remove(entry);
            }
            order=Enumerable.Range(0,3).OrderBy(i=>s.Delay[i]==0?2:s.Delay[i]<0?1:0)
                .ThenBy(i=>Settings.Names[i]==s.Fast?0:1).ThenBy(i=>s.Delay[i]).ToArray();
            s.DirectBytes=Interlocked.Read(ref directBytes);
            s.DirectCount=Interlocked.Read(ref directCount);
            s.FallbackCount=Interlocked.Read(ref proxyCount);
            s.CacheHits=Interlocked.Read(ref cacheHits);
            s.Probes=Interlocked.Read(ref attempts);
            s.Cached=cache.Count;
        }
        async void Accept() {
            while(!stopped) {
                try {
                    var client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if(stopped || !capacity.Wait(0)){client.Close();continue;}
                    clients.TryAdd(client,0);
                    Handle(client);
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
        async void Handle(TcpClient source) {
            TcpClient target=null;
            bool ready=false;
            try {
                if(stopped || !Peer.IsCore(source,CoreId)) return;
                source.NoDelay=true;
                var input=source.GetStream();
                bool direct=false;
                var early=new ArraySegment<byte>();
                using(var deadline=new Timer(_=>source.Close(),null,18000,Timeout.Infinite)) {
                    var greeting=await Read(input,2).ConfigureAwait(false);
                    if(greeting[0]!=5 || !(await Read(input,greeting[1]).ConfigureAwait(false)).Contains((byte)0))return;
                    await Write(input,new byte[]{5,0}).ConfigureAwait(false);
                    var head=await Read(input,4).ConfigureAwait(false);
                    if(head[0]!=5 || head[1]!=1 || head[2]!=0)return;
                    byte[] addr=await Address(input,head[3]).ConfigureAwait(false);
                    string host=head[3]==3?Encoding.ASCII.GetString(addr).TrimEnd('.').ToLowerInvariant():new IPAddress(addr).ToString();
                    var bytes=await Read(input,2).ConfigureAwait(false);
                    int port=bytes[0]*256+bytes[1];
                    if(port==0 || host.Length==0 || host.Length>253 || Uri.CheckHostName(host)==UriHostNameType.Unknown ||
                        host.Any(c=>c<=32 || c>=127))return;
                    Settings cfg=config;
                    if(!cfg.UseSmart)return;
                    target=await ChooseDirect(host,port,cfg).ConfigureAwait(false);
                    direct=target!=null;
                    if(!direct) {
                        var tunnel=await ViaProxy(host,port,cfg).ConfigureAwait(false);
                        target=tunnel.Item1;
                        early=tunnel.Item2;
                    }
                    if(stopped)throw new IOException();
                    exits[source]=Tuple.Create(host+":"+port,direct ? 0 : ((IPEndPoint)target.Client.RemoteEndPoint).Port);
                    await Write(input,new byte[]{5,0,0,1,0,0,0,0,0,0}).ConfigureAwait(false);
                    ready=true;
                }
                if(direct)Interlocked.Increment(ref directCount);else Interlocked.Increment(ref proxyCount);
                target.NoDelay=true;
                var remote=target.GetStream();
                if(early.Count>0)await input.WriteAsync(early.Array,early.Offset,early.Count).ConfigureAwait(false);
                var up=Pump(input,remote,target,direct);
                var down=Pump(remote,input,source,direct);
                var first=await Task.WhenAny(up,down).ConfigureAwait(false);
                if(first==up && !first.IsFaulted) await Task.WhenAny(down,Task.Delay(30000)).ConfigureAwait(false);
                target.Close();source.Close();
                await Task.WhenAll(up,down).ConfigureAwait(false);
            } catch(Exception) {
                if(!ready) try {SendFailure(source);} catch(Exception) {}
            } finally {
                if(target!=null)target.Close();
                Tuple<string,int> removed;exits.TryRemove(source,out removed);
                source.Close();byte ignored;clients.TryRemove(source,out ignored);capacity.Release();
            }
        }
        static void SendFailure(TcpClient client) {
            client.SendTimeout=500;
            client.GetStream().Write(new byte[]{5,1,0,1,0,0,0,0,0,0},0,10);
        }
        async Task Pump(Stream from,Stream to,TcpClient receiver,bool direct) {
            var buf=buffers.TakeBuffer(Chunk);
            try {
                while(!stopped) {
                    int n=await from.ReadAsync(buf,0,buf.Length).ConfigureAwait(false);
                    if(n==0)break;
                    await to.WriteAsync(buf,0,n).ConfigureAwait(false);
                    if(direct)Interlocked.Add(ref directBytes,n);
                }
            } finally {buffers.ReturnBuffer(buf);}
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
        static async void Observe(Task task){try {await task.ConfigureAwait(false);}catch(Exception){}}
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
        async Task<TcpClient> ChooseDirect(string host,int port,Settings cfg) {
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
                        if(ip!=null && !stopped && remaining>0)connection=await Dial(ip,port,remaining).ConfigureAwait(false);
                    } catch(InvalidOperationException){throw;}
                    catch(Exception) {connection=null;}
                    if(!stopped && revision==generation) {
                        if(cache.Count>=2048)cache.Clear();
                        cache[key]=new Decision {Address=connection==null?null:ip,Until=Now().AddMinutes(connection==null?2:15)};
                    }
                    return connection;
                }
            } finally {gate.Release();}
            return await DialCached(key,known,port,cfg.DirectTimeout).ConfigureAwait(false);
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
        // Talk to an already configured loopback upstream, never to the system proxy.
        async Task<Tuple<TcpClient,ArraySegment<byte>>> ViaProxy(string host,int port,Settings cfg,int[] candidates=null) {
            foreach(int i in candidates??order) {
                if(stopped || cfg.Ports[i]==Port || cfg.Ports[i]==cfg.Port)continue;
                TcpClient tcp=null;
                try {
                    var early=new ArraySegment<byte>();
                    tcp=await Dial(IPAddress.Loopback,cfg.Ports[i],500).ConfigureAwait(false);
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
                } catch(Exception) {if(tcp!=null)tcp.Close();}
            }
            throw new IOException("没有可用的上游线路");
        }
        internal async Task<bool> ServiceTls(string host,Settings cfg,int index) {
            try {
                var tunnel=await ViaProxy(host,443,cfg,new[]{index}).ConfigureAwait(false);
                using(var client=tunnel.Item1)
                using(var timer=new Timer(_=>client.Close(),null,4500,Timeout.Infinite))
                using(var tls=new SslStream(client.GetStream(),false)) {
                    await tls.AuthenticateAsClientAsync(host,null,SslProtocols.None,false).ConfigureAwait(false);
                    return tls.IsAuthenticated;
                }
            } catch(Exception) {return false;}
        }
        public void Dispose() {
            stopped=true;listener.Stop();
            NetworkChange.NetworkAddressChanged-=NetworkChanged;
            foreach(var c in clients.Keys)c.Close();
            Clear();
        }
    }
}
