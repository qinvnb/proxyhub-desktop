using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace ProxyHub {
    sealed class RouteRow {
        internal string Process,Target,Rule,Exit,Chain,Id;
        internal int Index;
        internal bool IsAg,Managed;
    }
    sealed class RouteReport {
        internal string Note;
        internal string[] Service;
        internal RouteRow[] Rows;
    }
    public sealed partial class Engine {
        volatile Settings routing;
        AgRoute ag;
        void ConfigureService(Settings next) {
            bool reset=routing==null || !routing.Ports.SequenceEqual(next.Ports) ||
                !routing.Protocols.SequenceEqual(next.Protocols) || routing.AgPreferred!=next.AgPreferred ||
                routing.Managed(Services.Ag)!=next.Managed(Services.Ag) || routing.WatchAntigravity!=next.WatchAntigravity || routing.Mode!=next.Mode || routing.Rules!=next.Rules;
            lock(exitGate)routing=next.Copy();
            if(!reset)return;
            ag=new AgRoute();
            if(!next.Managed(Services.Ag) && next.WatchAntigravity && next.Mode==0 && (next.Rules??"").Contains(AgRoute.Group))
                ag.Log=new AgLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Antigravity\logs\language_server.log"));
        }
        static async Task<int> CheckEndpoints(SmartRoute adapter,Settings cfg,int i) {
            var model=adapter.ServiceTls(AgRoute.Daily,cfg,i);
            var license=adapter.ServiceTls(AgRoute.License,cfg,i);
            await Task.WhenAll(model,license).ConfigureAwait(false);
            return !model.Result ? 0 : license.Result ? 2 : 1;
        }
        void ProbeEndpoints(DateTime now,bool manual) {
            if(ag.Checking!=null && ag.Checking.IsCompleted) {
                if(!ag.Checking.IsFaulted)ag.Sample(ag.Checking.Result,now);
                else {var ignored=ag.Checking.Exception;ag.NextCheck=now.AddMinutes(1);}
                ag.Checking=null;
            }
            if(ag.Checking!=null || (!manual && now<ag.NextCheck))return;
            if(!manual && !ag.Pending) {
                var processes=Process.GetProcessesByName("language_server");
                foreach(var p in processes)p.Dispose();
                if(processes.Length==0){ag.NextCheck=now.AddSeconds(30);return;}
            }
            var adapter=Smart;
            var cfg=routing;
            ag.Checking=Task.WhenAll(Enumerable.Range(0,3).Select(i=>CheckEndpoints(adapter,cfg,i)));
        }
        internal void CheckEndpointsNow() {
            lock(reloadGate) {
                if(Smart==null)return;
                if(routing.Managed(Services.Ag))Smart.Book.StartCheck(Services.Ag,true);
                else ProbeEndpoints(DateTime.Now,true);
            }
        }
        void CheckService(string current,Lazy<RouteRow[]> snapshot) {
            int index=Array.IndexOf(Settings.Names,current);
            if(index<0 || routing.Mode!=0)return;
            DateTime now=DateTime.Now;
            if(ag.Active<0)ag.Select(index,now,"按服务首选线路");
            if(ag.Log!=null) {
                var value=ag.Log.Read(ag.Since);
                if(value==AgLog.Event.Generation && ag.Feedback[index]=="已发起生成" && ag.LicenseErrors==0)value=AgLog.Event.None;
                if(value!=AgLog.Event.None && !ag.Pending && index==ag.Active) {
                    bool license=value==AgLog.Event.License;
                    var matches=snapshot.Value.Where(r=>r.IsAg && r.Managed &&
                        (r.Target==AgRoute.License)==license).ToArray();
                    // Ignore ambiguous routes and observations from another application.
                    if(matches.Length>0 && matches.All(r=>r.Index==index))ag.Observe(value,now);
                }
                ProbeEndpoints(now,false);
            }
            if(ag.Log==null) {
                if(ag.Checking!=null && ag.Checking.IsCompleted) {
                    ag.Sample(ag.Checking.Result,now);
                    ag.Checking=null;
                }
                if(ag.Pending)ag.Pending=false;
                if(index!=ag.Active)ag.Select(index,now,"当前线路");
                return;
            }
            int next=ag.Choose(routing.AgPreferred,now);
            if(next<0) {
                if(ag.Until[index]<=now && ag.Tls[index]>0)ag.Select(index,now,"冷却结束，等待应用验证");
                return;
            }
            if(next==index)return;
            var old=ag.Pending ? snapshot.Value.Where(r=>r.Managed && r.IsAg && r.Index==index).ToArray() : new RouteRow[0];
            Request("PUT","/proxies/"+AgRoute.Group,Settings.Encode(new {name=Settings.Names[next]}));
            string reason=ag.Pending ? routing.Ports[index]+" "+ag.Reason : "恢复已选线路";
            ag.Select(next,now,reason);
            // Only retire this application's failed, managed tunnels. Never replay a request.
            foreach(var row in old) {
                Guid id;
                if(Guid.TryParseExact(row.Id,"D",out id))
                    try {Request("DELETE","/connections/"+id);}catch(IOException){}
            }
        }
        string ServiceNote() {
            if(routing.Managed(Services.Ag)) {
                var view=Smart.Book.View(Services.Ag);
                return "Antigravity "+(view.Active<0?"暂无可用线路":Settings.Labels[view.Active]+" · "+routing.Ports[view.Active])+"    "+view.Note;
            }
            if(ag.Active<0 || routing.Mode!=0)return "Antigravity 专用组未启用";
            return "Antigravity   "+Settings.Labels[ag.Active]+"  ·  "+routing.Ports[ag.Active]+"     "+
                (ag.Pending?"等待可用备选线路，"+ag.Reason:ag.Reason)+
                (ag.Log==null?"    ·    自动检测已关闭":!ag.Log.Available?"    ·    等待应用日志":"");
        }
        static string Field(Map value,string key) {
            object obj;
            return value.TryGetValue(key,out obj) ? Convert.ToString(obj) : "";
        }
        // A Mihomo connection ID is stable for its lifetime. Never pair sockets by start time
        // or equate the application's source port with the core's internal SOCKS port.
        internal sealed class ExitSample {
            internal readonly SmartRoute Adapter;
            internal readonly Settings Config;
            internal readonly long Version;
            internal readonly Dictionary<Guid,Tuple<string,int>> Known=new Dictionary<Guid,Tuple<string,int>>();
            readonly Dictionary<Guid,Tuple<string,int>> previous;
            internal ExitSample(Dictionary<Guid,Tuple<string,int>> last,SmartRoute adapter,Settings config,long version) {
                previous=last;Adapter=adapter;Config=config;Version=version;
            }
            internal int Resolve(string id,string target,HashSet<int> ports) {
                int port=ports.Count==1?ports.First():-1;
                Guid key;
                if(!Guid.TryParseExact(id,"D",out key) || key==Guid.Empty)return port;
                Tuple<string,int> known;
                if(previous.TryGetValue(key,out known)) {
                    if(known.Item1!=target || !ports.Contains(known.Item2))return -1;
                    port=known.Item2;
                }
                if(port>=0)Known[key]=Tuple.Create(target,port);
                return port;
            }
        }
        // Reserve order before requesting /connections. A lazy parse can finish out of order.
        // Published dictionaries are immutable. Never hold this lock across pipe or process I/O.
        readonly object exitGate=new object();
        long sampleVersion,publishedVersion;
        Dictionary<Guid,Tuple<string,int>> knownExits=new Dictionary<Guid,Tuple<string,int>>();
        ExitSample BeginSample() {
            lock(exitGate) {
                if(Smart==null)throw new ObjectDisposedException("Engine");
                return new ExitSample(knownExits,Smart,routing,++sampleVersion);
            }
        }
        bool Publish(ExitSample sample) {
            lock(exitGate) {
                if(sample.Adapter!=Smart || sample.Config!=routing || sample.Version<=publishedVersion)return false;
                knownExits=sample.Known;
                publishedVersion=sample.Version;
                return true;
            }
        }
        bool IsPublished(ExitSample sample) {
            lock(exitGate)return sample.Adapter==Smart && sample.Config==routing && sample.Version==publishedVersion;
        }
        internal static RouteRow Describe(Map connection,Settings cfg,Dictionary<string,HashSet<int>> exits,string image,ExitSample sample=null) {
            var md=(Map)connection["metadata"];
            string host=Field(md,"host");
            if(host=="")host=Field(md,"destinationIP");
            string process=Path.GetFileName(image)??"";
            if(String.IsNullOrEmpty(process))process=Field(md,"process");
            if(Field(md,"inboundName")==Settings.SkyInbound)process="Skydive.exe";
            var chain=((System.Collections.IEnumerable)connection["chains"]).Cast<string>().ToArray();
            string key=chain.FirstOrDefault()??"";
            int index=Array.IndexOf(Settings.Names,key);
            string dest=index<0?key:Settings.Labels[index]+"  "+cfg.Ports[index];
            if(key=="AutoDirect" || key.StartsWith("Failover",StringComparison.Ordinal) || key.StartsWith("Service",StringComparison.Ordinal)) {
                HashSet<int> ports;
                dest=key=="AutoDirect"?"直连优先 · 待确认":"自动换线 · 待确认";
                string target=key+"|"+host.TrimEnd('.')+":"+Field(md,"destinationPort");
                if(exits.TryGetValue(target,out ports)) {
                    int port=sample!=null?sample.Resolve(Field(connection,"id"),target,ports):ports.Count==1?ports.First():-1;
                    if(port>=0) {
                        index=Array.IndexOf(cfg.Ports,port);
                        dest=port==0?"直接连接":index<0?"上游 "+port:Settings.Labels[index]+"  "+port;
                    } else if(ports.Count>1)dest="多个出口 "+String.Join("/",ports.OrderBy(p=>p).Select(p=>p==0?"直连":p.ToString()));
                }
            }
            string rule=Field(connection,"rule"),payload=Field(connection,"rulePayload");
            if(rule=="Match")rule=key=="AutoDirect"?"未匹配 · 直连优先":"默认规则";
            else if(rule=="ProcessName")rule="进程 "+payload;
            else if(rule=="Domain" || rule=="DomainSuffix")rule=chain.Contains(AgRoute.Group)?"Antigravity 专用":"域名 "+payload;
            else rule+=" "+payload;
            return new RouteRow {Process=process==""?"未识别":process,Target=host,Rule=rule,Exit=dest,Index=index,
                Chain=String.Join(" → ",chain.Reverse()),Id=Field(connection,"id"),Managed=chain.Contains(AgRoute.Group),
                IsAg=AgRoute.IsHost(host) && Services.IsAgServer(image)};
        }
        RouteRow[] Connections(ExitSample sample,string raw=null) {
            if(sample.Adapter!=Smart || sample.Config!=routing)return new RouteRow[0];
            var data=raw==null?Request("GET","/connections"):Settings.Decode<Map>(raw);
            var list=data["connections"] as System.Collections.IEnumerable;
            if(list==null){Publish(sample);return new RouteRow[0];}
            var rows=new List<RouteRow>();
            var settings=sample.Config;
            var owners=Peer.EntryOwners(settings.Port);
            var paths=new Dictionary<int,string>();
            var exits=sample.Adapter.ActiveExits();
            foreach(Map item in list) {
                var md=(Map)item["metadata"];
                int source,pid;
                string path=null;
                if(Field(md,"sourceIP")=="127.0.0.1" && Int32.TryParse(Field(md,"sourcePort"),out source) &&
                    owners.TryGetValue(source,out pid) && !paths.TryGetValue(pid,out path))
                    paths[pid]=path=Peer.ImagePath(pid);
                rows.Add(Describe(item,settings,exits,path,sample));
            }
            return Publish(sample)?rows.ToArray():new RouteRow[0];
        }
        internal RouteReport Report() {
            ExitSample sample;
            RouteReport report;
            lock(reloadGate) {
                sample=BeginSample();
                var now=DateTime.Now;
                report=new RouteReport {
                    Note=ServiceNote(),
                    Service=routing.Managed(Services.Ag)?sample.Adapter.Book.View(Services.Ag).Lanes.Select(x=>x.Probe+"  ·  "+x.Detail(DateTime.UtcNow)).ToArray():
                    Enumerable.Range(0,3).Select(i=>{
                        string tls=ag.Checking!=null?"检测中":ag.Tls[i]<0?"未检测":ag.Tls[i]==2?"两个接口 TLS 正常":ag.Tls[i]==1?"仅模型接口可达":"模型 TLS 失败";
                        return tls+"  ·  "+ag.Feedback[i]+(ag.Until[i]>now?"  ·  冷却至 "+ag.Until[i].ToString("HH:mm"):"");
                    }).ToArray()
                };
            }
            report.Rows=Connections(sample).OrderByDescending(r=>r.IsAg).ThenBy(r=>r.Process).ThenBy(r=>r.Target).ToArray();
            return report;
        }
    }
}
