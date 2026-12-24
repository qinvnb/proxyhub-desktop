using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    internal sealed class FailoverEvent {
        public DateTime Time;
        public string Host, From, To, Reason;
    }
    internal sealed class CircuitInfo {
        public string Host;
        public int UpstreamIndex, Strikes, RemainingSeconds;
    }

    sealed partial class SmartRoute {
        internal const int HedgeDelayMs=800;
        sealed class Circuit {
            public DateTime Until;
            public int Strikes;
        }
        readonly ConcurrentDictionary<string,Circuit> circuits=new ConcurrentDictionary<string,Circuit>();
        readonly List<FailoverEvent> events=new List<FailoverEvent>();
        readonly object healthLock=new object();
        readonly int[] lastDelay={-1,-1,-1};
        readonly DateTime[] upstreamDownUntil=new DateTime[3];
        string lastFast;
        long failoverCount;
        void NetworkChanged(object sender,EventArgs args){ Clear(); }
        internal void Clear() {
            lock(cache) {
                Interlocked.Increment(ref generation);
                cache.Clear();
                Book.ResetNetwork();
            }
            ResetCircuits();
        }
        internal void ResetCircuits() {
            lock(circuits)circuits.Clear();
            lock(healthLock) {
                for(int i=0;i<3;i++) upstreamDownUntil[i]=DateTime.MinValue;
            }
        }
        internal void Configure(Settings next) {
            Settings prev=config;
            bool portsChanged=!prev.Ports.SequenceEqual(next.Ports) || !prev.Protocols.SequenceEqual(next.Protocols);
            bool timeoutChanged=prev.DirectTimeout!=next.DirectTimeout;
            config=next.Copy();
            Book.Configure(next);
            if(timeoutChanged || portsChanged)lock(cache) {
                Interlocked.Increment(ref generation);
                if(timeoutChanged)cache.Clear();
            }
            if(portsChanged) {
                ResetCircuits();
                order=new[]{0,1,2};
                lock(healthLock) {
                    for(int i=0;i<3;i++) {
                        lastDelay[i]=-1;
                        upstreamDownUntil[i]=DateTime.MinValue;
                    }
                    lastFast=null;
                }
            }
        }
        internal void ReportHealth(int index, int delay) {
            if(index<0 || index>=3) return;
            bool recovered=false;
            lock(healthLock) {
                int prev=lastDelay[index];
                lastDelay[index]=delay;
                if(prev==0 && delay>0) {
                    upstreamDownUntil[index]=DateTime.MinValue;
                    recovered=true;
                }
                RecomputeOrderLocked();
            }
            if(recovered) ClearUpstreamCircuits(index);
        }
        void ClearUpstreamCircuits(int index) {
            string suffix="|"+index;
            foreach(var key in circuits.Keys) {
                if(key.EndsWith(suffix,StringComparison.Ordinal)) {
                    Circuit ignored;
                    circuits.TryRemove(key,out ignored);
                }
            }
        }
        void RecomputeOrderLocked() {
            order=Enumerable.Range(0,3)
                .OrderBy(i=>lastDelay[i]==0?2:lastDelay[i]<0?1:0)
                .ThenBy(i=>Settings.Names[i]==lastFast?0:1)
                .ThenBy(i=>lastDelay[i])
                .ToArray();
        }
        void RecordFailoverEvent(string host, int fromIndex, int toIndex, string reason) {
            if(fromIndex<0 || fromIndex>=3 || toIndex<0 || toIndex>=3 || fromIndex==toIndex) return;
            var ev=new FailoverEvent {
                Time=DateTime.Now,
                Host=host,
                From=Settings.Labels[fromIndex],
                To=Settings.Labels[toIndex],
                Reason=reason??"连接失败"
            };
            lock(events) {
                if(events.Count>=50) events.RemoveAt(0);
                events.Add(ev);
            }
        }
        internal List<FailoverEvent> SnapshotEvents() {
            lock(events) {
                var copy=new List<FailoverEvent>(events.Count);
                for(int i=events.Count-1;i>=0;i--) copy.Add(events[i]);
                return copy;
            }
        }
        internal List<CircuitInfo> SnapshotCircuits() {
            DateTime now=Now();
            var list=new List<CircuitInfo>();
            foreach(var entry in circuits) {
                if(entry.Value.Until<=now) continue;
                int sep=entry.Key.LastIndexOf('|');
                int idx;
                if(sep>0 && int.TryParse(entry.Key.Substring(sep+1),out idx) && idx>=0 && idx<3) {
                    list.Add(new CircuitInfo {
                        Host=entry.Key.Substring(0,sep),
                        UpstreamIndex=idx,
                        Strikes=entry.Value.Strikes,
                        RemainingSeconds=Math.Max(1,(int)Math.Ceiling((entry.Value.Until-now).TotalSeconds))
                    });
                }
            }
            list.Sort((a,b)=>b.RemainingSeconds.CompareTo(a.RemainingSeconds));
            return list;
        }
        internal void Update(State s) {
            DateTime now=Now();
            if(now>=nextCleanup) {
                nextCleanup=now.AddSeconds(30);
                foreach(var entry in cache)
                    if(entry.Value.Until<=now)((ICollection<KeyValuePair<string,Decision>>)cache).Remove(entry);
                foreach(var entry in circuits)
                    if(entry.Value.Until.AddMinutes(5)<=now)((ICollection<KeyValuePair<string,Circuit>>)circuits).Remove(entry);
            }
            var recovered=new List<int>();
            lock(healthLock) {
                for(int i=0;i<3;i++) {
                    int prev=lastDelay[i];
                    int cur=s.Delay[i];
                    if(cur>=0) {
                        lastDelay[i]=cur;
                        if(prev==0 && cur>0) {
                            upstreamDownUntil[i]=DateTime.MinValue;
                            recovered.Add(i);
                        }
                    }
                }
                lastFast=s.Fast;
                RecomputeOrderLocked();
            }
            foreach(int i in recovered) ClearUpstreamCircuits(i);
            s.DirectBytes=Interlocked.Read(ref directBytes);
            s.DirectCount=Interlocked.Read(ref directCount);
            s.FallbackCount=Interlocked.Read(ref proxyCount);
            s.CacheHits=Interlocked.Read(ref cacheHits);
            s.Probes=Interlocked.Read(ref attempts);
            s.FailoverCount=Interlocked.Read(ref failoverCount);
            s.Cached=cache.Count;
            int activeTrips=0;
            foreach(var entry in circuits)
                if(entry.Value.Until>now) activeTrips++;
            s.TrippedCount=activeTrips;
        }
        static string CircuitKey(string host, int index) { return host+"|"+index; }
        void TripCircuit(string host, int index, DateTime now) {
            string key=CircuitKey(host,index);
            lock(circuits) {
                MakeRoom(circuits,4096,key,now,x=>x.Until);
                Circuit prev;
                int strikes=(circuits.TryGetValue(key,out prev) && prev.Until.AddMinutes(5)>now?prev.Strikes:0)+1;
                circuits[key]=new Circuit {Strikes=strikes,Until=now.AddMinutes(strikes>=2?5:2)};
            }
        }
        void MarkUpstreamDown(int index, DateTime now) {
            lock(healthLock) upstreamDownUntil[index]=now.AddSeconds(20);
        }
        void ClearTrip(string host, int index) {
            Circuit ignored;
            circuits.TryRemove(CircuitKey(host,index),out ignored);
            lock(healthLock) upstreamDownUntil[index]=DateTime.MinValue;
        }
        List<int> BuildCandidates(string host, int preferred, DateTime now,bool fixedOrder) {
            // Match the dashboard's Prefer group in explicit failover mode.
            int[] snapshot=fixedOrder?new[]{0,1,2}:order;
            var baseOrder=new List<int>(3);
            if(preferred>=0 && preferred<3) {
                baseOrder.Add(preferred);
                foreach(int i in snapshot) if(i!=preferred) baseOrder.Add(i);
            } else {
                baseOrder.AddRange(snapshot);
            }
            var healthy=new List<int>(3);
            var degraded=new List<Tuple<DateTime,int>>(3);
            foreach(int i in baseOrder) {
                DateTime blockUntil=DateTime.MinValue;
                bool unhealthy;
                lock(healthLock) {
                    unhealthy=lastDelay[i]==0;
                    if(upstreamDownUntil[i]>blockUntil) blockUntil=upstreamDownUntil[i];
                }
                Circuit c;
                if(circuits.TryGetValue(CircuitKey(host,i),out c) && c.Until>blockUntil) blockUntil=c.Until;
                if(!unhealthy && blockUntil<=now) healthy.Add(i);
                else degraded.Add(Tuple.Create(unhealthy?DateTime.MaxValue:blockUntil,i));
            }
            degraded.Sort((x,y)=>x.Item1.CompareTo(y.Item1));
            foreach(var d in degraded) healthy.Add(d.Item2);
            return healthy;
        }

        sealed class Tunnel {
            internal TcpClient Client;
            internal int Index,Elapsed,Revision;
            internal ArraySegment<byte> Early;
        }

        // No application stream or request buffer is available to a candidate.
        // Only TCP, SOCKS5 and CONNECT handshakes may overlap.
        async Task<Tunnel> ConnectCandidate(string host,int port,Settings cfg,int index,CancellationToken cancel) {
            if(index<0) {
                var tcp=await ChooseDirect(host,port,cfg,cancel).ConfigureAwait(false);
                return tcp==null?null:new Tunnel {Client=tcp,Index=-1};
            }
            var result=await DialUpstream(host,port,cfg,index,cancel).ConfigureAwait(false);
            return new Tunnel {Client=result.Item1,Early=result.Item2,Index=index};
        }
        // The only retries happen before the SOCKS greeting completes, before Pump has access to any payload.
        async Task<Tunnel> ServiceTunnel(string host,int port,Settings cfg,int service) {
            int revision;
            foreach(int i in Book.Candidates(service,out revision)) {
                if(stopped)break;
                var timer=System.Diagnostics.Stopwatch.StartNew();
                try {
                    var result=await ConnectCandidate(host,port,cfg,i,CancellationToken.None).ConfigureAwait(false);
                    result.Elapsed=Math.Max(1,(int)timer.ElapsedMilliseconds);
                    result.Revision=revision;
                    if(Services.Owns(service,host))Book.Selected(service,i,revision);
                    return result;
                } catch(Exception) {
                    if(!stopped && Services.Owns(service,host))Book.Network(service,i,false,0,null,revision);
                }
            }
            throw new IOException("该服务暂无可用线路");
        }
        static async Task Discard(Task<Tunnel> pending) {
            try {
                var t=await pending.ConfigureAwait(false);
                if(t!=null)t.Client.Close();
            } catch(Exception) {}
        }

        async Task<Tunnel> SelectTunnel(string host,int port,Settings cfg,bool direct,int preferred) {
            var choices=BuildCandidates(host,preferred,Now(),cfg.Mode==2);
            int revision=generation;
            int first=preferred>=0?preferred:order[0];
            if(direct)choices.Insert(0,-1);
            var running=new Dictionary<Task<Tunnel>,int>();
            string reason="线路冷却或不可用";
            int next=0;
            using(var stop=new CancellationTokenSource()) {
                Task stagger=null;
                try {
                    while(!stopped) {
                        if(stagger==null && next<choices.Count) {
                            int i=choices[next++];
                            running.Add(ConnectCandidate(host,port,cfg,i,stop.Token),i);
                            if(next<choices.Count)stagger=Task.Delay(i<0?Math.Min(350,Math.Max(150,cfg.DirectTimeout/4)):HedgeDelayMs,stop.Token);
                        }
                        if(running.Count==0)break;
                        var pending=new List<Task>(running.Keys);
                        if(stagger!=null)pending.Add(stagger);
                        var completed=await Task.WhenAny(pending).ConfigureAwait(false);
                        if(completed==stagger) {
                            stagger=null;
                            continue;
                        }
                        var task=(Task<Tunnel>)completed;
                        int index=running[task];
                        running.Remove(task);
                        Tunnel result=null;
                        try {result=await task.ConfigureAwait(false);}
                        catch(Exception e) {
                            if(index<0)throw;
                            if(!stopped && revision==generation) {
                                if(e is SocketException && ((SocketException)e).SocketErrorCode==SocketError.ConnectionRefused)
                                    MarkUpstreamDown(index,Now());
                                TripCircuit(host,index,Now());
                                reason="连接或代理握手失败";
                            }
                        }
                        if(result==null) {stagger=null;continue;}
                        if(index>=0) {
                            foreach(int slow in running.Values) {
                                if(slow<0) {
                                    Remember(host+"|"+port,null,revision);
                                    continue;
                                }
                                if(revision!=generation || choices.IndexOf(slow)>choices.IndexOf(index))continue;
                                TripCircuit(host,slow,Now());
                                reason="备用线路先连接成功";
                            }
                            if(index!=first) {
                                Interlocked.Increment(ref failoverCount);
                                RecordFailoverEvent(host,first,index,reason);
                            }
                        }
                        return result;
                    }
                    throw new IOException("没有可用的上游线路");
                } finally {
                    stop.Cancel();
                    foreach(var t in running.Keys)Track(()=>Discard(t));
                }
            }
        }

        // Observe only the first response prefix. Even on failure, pass the
        // original response through and change routing only for future sockets.
        sealed class FirstResponse : IDisposable {
            readonly byte[] prefix=new byte[12];
            readonly Action<bool> report;
            Timer timer;
            int count;
            volatile bool sent,complete;
            bool slow;
            internal FirstResponse(Action<bool> reportResult) {report=reportResult;}
            internal void Sent() {
                if(sent || complete)return;
                lock(prefix) {
                    if(sent || complete)return;
                    sent=true;
                    if(count==0)timer=new Timer(Slow,null,4500,Timeout.Infinite);
                }
            }
            void Slow(object state) {
                lock(prefix) {
                    if(complete || count>0)return;
                    // Leave the stream alive. A late success removes the cooldown.
                    slow=true;
                    report(true);
                }
            }
            internal void Receive(byte[] data,int offset,int length) {
                if(complete)return;
                lock(prefix) {
                    if(complete)return;
                    if(timer!=null){timer.Dispose();timer=null;}
                    if(!Observe(data,offset,length))return;
                    complete=true;
                    if(!slow || !IsError)report(IsError);
                }
            }
            internal void End() {
                lock(prefix) {
                    if(complete)return;
                    complete=true;
                    if(timer!=null)timer.Dispose();
                    if(sent && !slow && count==0)report(true);
                }
            }
            public void Dispose() {
                lock(prefix) {
                    complete=true;
                    if(timer!=null)timer.Dispose();
                }
            }
            bool Observe(byte[] data,int offset,int length) {
                int n=Math.Min(length,prefix.Length-count);
                Buffer.BlockCopy(data,offset,prefix,count,n);
                count+=n;
                return count==prefix.Length || (count>=7 && prefix[0]==0x15) ||
                    (count>0 && prefix[0]!=0x15 && prefix[0]!='H');
            }
            bool IsError {
                get {
                    return (count>=7 && prefix[0]==0x15 && prefix[1]==3 && prefix[5]==2) ||
                        (count==12 && Encoding.ASCII.GetString(prefix,0,7)=="HTTP/1." &&
                         prefix[8]==' ' && prefix[9]=='5' && prefix[10]=='0' && prefix[11]>='2' && prefix[11]<='4');
                }
            }
        }
    }
}
