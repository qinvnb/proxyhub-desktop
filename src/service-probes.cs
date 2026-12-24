using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyHub {
    sealed class EndpointResult {
        internal bool Online;
        internal int Milliseconds;
        internal string Label;
        internal EndpointResult(string label,bool online=false,int ms=0) {
            Label=label;Online=online;Milliseconds=ms;
        }
    }

    sealed partial class SmartRoute {
        // Only the fixed origin root is probed. No API payloads, redirects, cookies or authorization.
        internal async Task<EndpointResult> CheckServiceEndpoint(int id,Settings cfg,int index) {
            string host=Services.Hosts[id];
            var watch=Stopwatch.StartNew();
            try {
                if(id==Services.Ag) {
                    bool model=await ServiceTls(host,cfg,index).ConfigureAwait(false);
                    if(!model)return new EndpointResult("模型 TLS 失败");
                    bool license=await ServiceTls(AgRoute.License,cfg,index).ConfigureAwait(false);
                    return new EndpointResult(license?"双接口 TLS":"仅模型 TLS",true,(int)watch.ElapsedMilliseconds);
                }
                var tunnel=await DialUpstream(host,443,cfg,index,CancellationToken.None).ConfigureAwait(false);
                using(var client=tunnel.Item1)
                using(var timer=new Timer(_=>client.Close(),null,4500,Timeout.Infinite))
                using(var tls=new SslStream(client.GetStream(),false)) {
                    await tls.AuthenticateAsClientAsync(host,null,SslProtocols.None,false).ConfigureAwait(false);
                    if(!tls.IsAuthenticated)return new EndpointResult("TLS 失败");
                    var request=Encoding.ASCII.GetBytes("HEAD / HTTP/1.1\r\nHost: "+host+"\r\nConnection: close\r\n\r\n");
                    await Write(tls,request).ConfigureAwait(false);
                    var header=Encoding.ASCII.GetString(await Read(tls,12).ConfigureAwait(false));
                    int code;
                    if(!header.StartsWith("HTTP/1.") || !int.TryParse(header.Substring(9),out code))
                        return new EndpointResult("响应异常");
                    return new EndpointResult("HTTP "+code,code>=100 && code<500,(int)watch.ElapsedMilliseconds);
                }
            } catch(Exception){return new EndpointResult("连接失败");}
        }
    }

    sealed partial class ServiceBook {
        internal Func<int,Settings,int,Task<EndpointResult>> Probe;
        readonly SemaphoreSlim budget=new SemaphoreSlim(3);
        // Warm once for a newly started desktop application. Thereafter only actual use keeps probing alive.
#if !PROXYHUB_TESTS
        DateTime nextScan;
        readonly bool[] running=new bool[Services.Git];
        void Warm() {
            if(Clock()<nextScan)return;
            nextScan=Clock().AddMinutes(1);
            lock(gate)if(closed || !Enumerable.Range(0,running.Length).Any(cfg.Managed))return;
            var seen=new bool[running.Length];
            try {
                foreach(var process in Process.GetProcesses())using(process) {
                    try {
                        var name=process.ProcessName;
                        if(name.Equals("language_server",StringComparison.OrdinalIgnoreCase)) {
                            if(!seen[Services.Ag])seen[Services.Ag]=Services.IsAgServer(Peer.ImagePath(process.Id));
                        } else if(name.Equals("Antigravity",StringComparison.OrdinalIgnoreCase))seen[Services.Ag]=true;
                        else {
                            int id=Services.MatchKey("@"+name+".exe");
                            if(id>=0)seen[id]=true;
                        }
                    } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
                }
            } catch(InvalidOperationException) {return;} catch(System.ComponentModel.Win32Exception) {return;}
            lock(gate)for(int id=0;id<running.Length;id++) {
                if(seen[id] && !running[id] && cfg.Managed(id))slots[id].LastUse=Clock();
                running[id]=seen[id] && cfg.Managed(id);
            }
        }
#endif
        internal void Tick(string fast=null) {
            lock(gate) {
                if(closed)return;
                fastest=Array.IndexOf(Settings.Names,fast);
                for(int i=0;i<slots.Length;i++)Advance(i,Clock());
            }
#if !PROXYHUB_TESTS
            Warm();
#endif
            for(int i=0;i<slots.Length;i++)StartCheck(i,false);
        }
        internal bool StartCheck(int id,bool manual) {
            Settings current;
            int revision;
            lock(gate) {
                var slot=slots[id];var now=Clock();
                if(closed || Probe==null || slot.Busy || !cfg.Managed(id))return false;
                if(!manual && (Services.Locked(cfg.ServiceModes[id]) || now<slot.NextProbe || now-slot.LastUse>TimeSpan.FromMinutes(8)))return false;
                if(now-slot.LastProbe<TimeSpan.FromSeconds(manual?15:10))return false;
                slot.LastProbe=now;slot.NextProbe=now.AddMinutes(3);slot.Busy=true;
                current=cfg;revision=epoch;
            }
            SmartRoute.Observe(Task.Run(()=>Check(id,current,revision)));
            return true;
        }
        // A slot stays busy until all its queued and active measurements have released the budget.
        void DisposeBudgetIfIdle() {
            if(closed && !slots.Any(s=>s.Busy))budget.Dispose();
        }
        async Task Check(int id,Settings current,int revision) {
            try {
                await Task.WhenAll(Enumerable.Range(0,3).Select(i=>Measure(id,i,current,revision))).ConfigureAwait(false);
            } finally {
                lock(gate) {
                    slots[id].Busy=false;
                    DisposeBudgetIfIdle();
                }
            }
        }
        async Task Measure(int id,int index,Settings current,int revision) {
            await budget.WaitAsync().ConfigureAwait(false);
            try {
                lock(gate)if(closed || epoch!=revision)return;
                EndpointResult result;
                try {result=await Probe(id,current,index).ConfigureAwait(false);}
                catch(Exception){result=new EndpointResult("检测失败");}
                lock(gate) {
                    if(closed || revision!=epoch)return;
                    Network(id,index,result.Online,result.Milliseconds,result.Label);
                }
            } finally {budget.Release();}
        }
    }
}
