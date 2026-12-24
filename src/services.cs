using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ProxyHub {
    static class Services {
        internal const int Cursor=0,Ag=1,Claude=2,Gpt=3,Git=4,Legacy=7;
        internal static readonly string[] Names={"Cursor","Antigravity","Claude","ChatGPT","GitHub"};
        internal static readonly string[] Policies={"自动选择","优先 Phantom","优先 Clash","优先 v2rayN","锁定 Phantom","锁定 Clash","锁定 v2rayN","按原规则"};
        internal static readonly string[][] Keys={
            new[]{"cursor.sh","cursor.com","cursorapi.com","cursor-cdn.com","cursor-marketplace.com","@Cursor.exe","@cursor-agent.exe"},
            new[]{AgRoute.Daily,"cloudcode-pa.googleapis.com",AgRoute.License},
            new[]{"claude.ai","claude.com","anthropic.com","@claude.exe"},
            new[]{"chatgpt.com","openai.com","oaistatic.com","oaiusercontent.com","@ChatGPT.exe","@codex.exe"},
            new[]{"github.com","githubusercontent.com"}
        };
        internal static readonly string[] Hosts={"api2.cursor.sh",AgRoute.Daily,"api.anthropic.com","api.openai.com","github.com"};
        internal static bool Locked(int mode) {return mode>=4 && mode<=6;}
        internal static int MatchKey(string key) {
            for(int i=0;i<Keys.Length;i++)if(Keys[i].Contains(key,StringComparer.OrdinalIgnoreCase))return i;
            return -1;
        }
        internal static bool Owns(int id,string host) {
            return Keys[id].Any(k=>!k.StartsWith("@") && (host.Equals(k,StringComparison.OrdinalIgnoreCase) ||
                (id!=Ag && host.EndsWith("."+k,StringComparison.OrdinalIgnoreCase))));
        }
        internal static bool OwnsProcess(int id,string exe) {
            return !String.IsNullOrEmpty(exe) && Keys[id].Contains("@"+exe,StringComparer.OrdinalIgnoreCase);
        }
        internal static bool IsAgServer(string path) {
            return !String.IsNullOrEmpty(path) && path.EndsWith(@"\language_server.exe",StringComparison.OrdinalIgnoreCase)
                && path.IndexOf(@"\antigravity\",StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal static int Seed(Settings cfg,int id) {
            foreach(string line in (cfg.Rules??"").Split('\n')) {
                var pair=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(pair.Length==2 && MatchKey(pair[0])==id) {
                    int seed=Array.IndexOf(Settings.Names,pair[1]);
                    if(seed>=0)return seed;
                }
            }
            return id==Ag?cfg.AgPreferred:-1;
        }
    }

    enum Signal { None,Success,Region,Models,Account,Quota,Network,Started,License }
    sealed class ServiceLane {
        public int Confirmed,Rejected,Pass,Fail,Strikes,Latency,Response,Streak,ProbeFailures;
        public long Updated,Until,Verified;
        public Signal Last;
        public long NetworkUntil,RegionUntil,ModelsUntil,LegacyUntil;
        public int NetworkStrikes,RegionStrikes,ModelsStrikes;
        // Keep the aggregate fields readable by earlier desktop builds.
        internal bool ValidUntil(long limit) {
            return Until<=limit && LegacyUntil<=limit && NetworkUntil<=limit && RegionUntil<=limit && ModelsUntil<=limit;
        }
        internal void Migrate() {
            if(NetworkUntil!=0 || RegionUntil!=0 || ModelsUntil!=0 || LegacyUntil!=0){Summarize();return;}
            if(Until<=0)return;
            if(Last==Signal.Network){NetworkUntil=Until;NetworkStrikes=Strikes;}
            else if(Last==Signal.Models){ModelsUntil=Until;ModelsStrikes=Strikes;}
            else if(Last==Signal.Region){RegionUntil=Until;RegionStrikes=Strikes;}
            else LegacyUntil=Until; // An intervening quota/account message could mask the original cause.
        }
        void Summarize() {
            Until=Math.Max(LegacyUntil,Math.Max(NetworkUntil,Math.Max(RegionUntil,ModelsUntil)));
            Strikes=Until==RegionUntil?RegionStrikes:Until==ModelsUntil?ModelsStrikes:NetworkStrikes;
        }
        internal void ResetNetwork() {
            NetworkUntil=0;NetworkStrikes=ProbeFailures=Streak=0;
            if(Last==Signal.Network)Last=Signal.None;
            Summarize();
        }
        internal void Confirm() {
            LegacyUntil=RegionUntil=ModelsUntil=0;RegionStrikes=ModelsStrikes=0;
            ResetNetwork();
        }
        static long Deadline(DateTime now,int minutes,ref int strikes) {
            strikes=Math.Max(1,Math.Min(4,strikes+1));
            return now.AddMinutes(Math.Min(120,minutes<<(strikes-1))).Ticks;
        }
        internal bool Cool(Signal reason,DateTime now) {
            if(reason==Signal.Network) {
                if(NetworkUntil>now.Ticks)return false;
                NetworkUntil=Deadline(now,3,ref NetworkStrikes);
            } else if(reason==Signal.Region) {
                if(RegionUntil>now.Ticks)return false;
                RegionUntil=Deadline(now,30,ref RegionStrikes);
            } else {
                if(ModelsUntil>now.Ticks)return false;
                ModelsUntil=Deadline(now,10,ref ModelsStrikes);
            }
            Summarize();
            return true;
        }
        internal string Probe="待检测";
        internal ServiceLane Copy(){return (ServiceLane)MemberwiseClone();}
        internal int Score {
            get {
                double success=(1.0+Confirmed)/(2.0+Confirmed+Rejected);
                double stable=(2.0+Pass)/(3.0+Pass+Fail);
                double history=Verified>0?1:Rejected>0?0:0.5;
                return (int)Math.Round(45*success+25*stable+15*Speed(Response)+10*Speed(Latency)+5*history);
            }
        }
        static double Speed(int ms) {return ms>0?350.0/(350+ms):0.5;}
        internal bool Cooling(DateTime now) {return Until>now.Ticks;}
        internal string Detail(DateTime now) {
            var reason=!Cooling(now)?Last:Until==LegacyUntil?Signal.None:Until==RegionUntil?Signal.Region:Until==ModelsUntil?Signal.Models:Signal.Network;
            string state=reason==Signal.Region?"地区受限":reason==Signal.Models?"模型不可用":
                reason==Signal.Account?"请检查账号权限":reason==Signal.Quota?"额度或限流":
                reason==Signal.Network?"连接异常":reason==Signal.Success?"已确认可用":
                reason==Signal.Started?"已发起生成":reason==Signal.License?"配置接口受限":"业务待确认";
            return Cooling(now)?state+" · 冷却 "+Math.Ceiling(TimeSpan.FromTicks(Until-now.Ticks).TotalMinutes)+" 分":state;
        }
        internal string Rate {get{return Confirmed+Rejected==0?"—":Math.Round(100.0*Confirmed/(Confirmed+Rejected))+"%";}}
    }

    sealed class ServiceHistory {
        public string[] Lines;
        public ServiceLane[][] Lanes;
        public int[] Active;
    }
    sealed class ServiceView {
        internal int Active,RetryIn;
        internal bool Busy;
        internal ServiceLane[] Lanes;
        internal string Note;
    }

    // Scores and decisions are scoped to one service. The book never receives a request body.
    sealed partial class ServiceBook {
        readonly object gate=new object(),disk=new object();
        readonly string file;
        readonly List<string> events=new List<string>();
        sealed class Slot {
            internal int Seed,Challenger=-1;
            internal DateTime Since,Lead,LastUse,NextProbe,LastProbe,LastLicense;
            internal bool Busy;
            internal string Note="等待使用";
        }
        readonly Slot[] slots=Services.Names.Select(x=>new Slot()).ToArray();
        ServiceHistory history;
        Settings cfg;
        bool dirty,closed,flushQueued;
        int epoch,fastest=-1;
        internal string Issue {get;private set;}
        internal Func<DateTime> Clock=()=>DateTime.UtcNow;
        internal ServiceBook(Settings settings,string folder) {
            if(folder!=null) {
                file=Path.Combine(folder,"service-health.json");
                try {
                    if(File.Exists(file) && new FileInfo(file).Length<65536) {
                        var loaded=Settings.Decode<ServiceHistory>(File.ReadAllText(file));
                        if(loaded.Lines.Length==3 && loaded.Lanes.Length==slots.Length && loaded.Active.Length==slots.Length &&
                            loaded.Active.All(n=>n>=-1 && n<3) && loaded.Lanes.All(a=>a.Length==3 && a.All(x=>x!=null &&
                            x.Pass>=0 && x.Fail>=0 && x.Confirmed>=0 && x.Rejected>=0 &&
                            x.ValidUntil(Clock().AddHours(3).Ticks)))) {
                            history=loaded;
                            foreach(var lane in loaded.Lanes.SelectMany(a=>a))lane.Migrate();
                        }
                    }
                } catch(Exception) {Issue="历史记录无法读取，已重建。";}
            }
            if(history==null)history=new ServiceHistory {Lines=new string[3],
                Lanes=slots.Select(x=>new ServiceLane[3]).ToArray(),Active=slots.Select(x=>-1).ToArray()};
            Configure(settings);
        }
        internal void Configure(Settings settings) {
            lock(gate) {
                var now=Clock();
                epoch++;
                for(int s=0;s<slots.Length;s++) {
                    var slot=slots[s];
                    slot.Challenger=-1;slot.Seed=Services.Seed(settings,s);
                    slot.Since=now;
                    for(int i=0;i<3;i++) {
                        var row=history.Lanes[s][i];
                        if(history.Lines[i]!=Line(settings,i) || row==null || (row.Updated>0 && row.Updated<now.AddDays(-7).Ticks)) {
                            history.Lanes[s][i]=new ServiceLane();
                            slot.NextProbe=DateTime.MinValue;
                            if(history.Active[s]==i)history.Active[s]=-1;
                        }
                    }
                    if(settings.Managed(s) && (cfg==null || !cfg.Managed(s) || cfg.ServiceModes[s]!=settings.ServiceModes[s])) {
                        if(settings.ServiceModes[s]!=0)history.Active[s]=-1;
                        slot.Note="等待新连接";
                    }
                }
                for(int i=0;i<3;i++)history.Lines[i]=Line(settings,i);
                cfg=settings.Copy();
            }
        }
        static string Line(Settings settings,int i){return settings.Protocols[i]+":"+settings.Ports[i];}
        internal void QueueFlush() {
            lock(gate) {
                if(closed || flushQueued || !dirty || file==null)return;
                flushQueued=true;
            }
            SmartRoute.Observe(Task.Run(()=>Flush(false,true)));
        }
        internal void Flush(bool close=false,bool queued=false) {
            lock(disk) {
                string json;
                lock(gate) {
                    if(queued)flushQueued=false;
                    if(close && !closed){closed=true;DisposeBudgetIfIdle();}
                    if(!dirty || file==null)return;
                    json=Settings.Encode(history);dirty=false;
                }
                try {Settings.WriteJson(file,json);Issue=null;}
                catch(Exception){lock(gate)dirty=true;Issue="历史记录写入失败，仅本次有效。";}
            }
        }
        internal string[] Events(){lock(gate)return events.ToArray();}
        void Log(int id,string message) {
            if(events.Count>=50)events.RemoveAt(49);
            events.Insert(0,Clock().ToLocalTime().ToString("HH:mm:ss")+"    "+Services.Names[id]+"    "+message);
            slots[id].Note=message;
        }
        internal void ResetNetwork() {
            lock(gate) {
                if(closed)return;
                epoch++;
                var now=Clock();
                for(int i=0;i<slots.Length;i++) {
                    var slot=slots[i];
                    slot.NextProbe=slot.Since=now;
                    slot.Challenger=-1;
                    foreach(var lane in history.Lanes[i]) {
                        if(lane.NetworkUntil!=0 || lane.NetworkStrikes!=0 || lane.ProbeFailures!=0 || lane.Streak!=0 || lane.Last==Signal.Network) {
                            lane.ResetNetwork();dirty=true;
                        }
                    }
                    Advance(i,now);
                }
            }
        }
        List<int> Order(int id,DateTime now) {
            var mode=cfg.ServiceModes[id];
            if(Services.Locked(mode))return new List<int>{mode-4};
            var rows=history.Lanes[id];
            var slot=slots[id];
            return Enumerable.Range(0,3).Where(i=>!rows[i].Cooling(now))
                .OrderByDescending(i=>mode>0 && i==mode-1).ThenByDescending(i=>rows[i].Score)
                .ThenByDescending(i=>i==slot.Seed).ThenByDescending(i=>i==fastest).ToList();
        }
        int Challenger(int id,List<int> ranked) {
            int current=history.Active[id];
            if(cfg.ServiceModes[id]!=0 || !ranked.Contains(current) || ranked[0]==current)return -1;
            var rows=history.Lanes[id];
            return rows[ranked[0]].Score>=rows[current].Score+10?ranked[0]:-1;
        }
        void Advance(int id,DateTime now) {
            if(!cfg.Managed(id) || cfg.ServiceModes[id]!=0 || history.Active[id]<0)return;
            var slot=slots[id];
            int best=Challenger(id,Order(id,now));
            if(slot.Challenger!=best){slot.Challenger=best;slot.Lead=now;}
        }
        int[] Rank(int id,DateTime now) {
            var ranked=Order(id,now);
            int current=history.Active[id];
            var slot=slots[id];
            if(cfg.ServiceModes[id]==0 && ranked.Contains(current) && ranked[0]!=current &&
                (slot.Challenger!=ranked[0] || Challenger(id,ranked)<0 || now-slot.Lead<TimeSpan.FromSeconds(45))) {
                ranked.Remove(current);ranked.Insert(0,current);
            }
            return ranked.ToArray();
        }
        internal ServiceView View(int id) {
            lock(gate) {
                var slot=slots[id];
                int active=cfg.Managed(id)?Rank(id,Clock()).DefaultIfEmpty(-1).First():-1;
                return new ServiceView {Active=active,Busy=slot.Busy,Note=slot.Note,
                    RetryIn=Math.Max(0,(int)Math.Ceiling(15-(Clock()-slot.LastProbe).TotalSeconds)),
                    Lanes=history.Lanes[id].Select(l=>l.Copy()).ToArray()};
            }
        }
        internal int[] Candidates(int id) {int unused;return Candidates(id,out unused);}
        internal int[] Candidates(int id,out int revision) {
            lock(gate) {
                revision=epoch;
                if(closed || !cfg.Managed(id))return new int[0];
                slots[id].LastUse=Clock();
                return Rank(id,Clock());
            }
        }
        internal void Selected(int id,int index,int? revision=null) {
            lock(gate) {
                if(closed || !cfg.Managed(id) || (revision.HasValue && revision!=epoch))return;
                int old=history.Active[id];
                if(old==index)return;
                var slot=slots[id];
                slot.Since=Clock();slot.Challenger=-1;slot.LastLicense=DateTime.MinValue;
                if(old>=0)Log(id,Settings.Labels[old]+" → "+Settings.Labels[index]+"   ·   "+
                    (history.Lanes[id][old].Cooling(Clock())?"原线路冷却":"连接或评分变化"));
                else slot.Note="已选择 "+Settings.Labels[index];
                history.Active[id]=index;dirty=true;
                Advance(id,slot.Since);
            }
        }
        internal void Feedback(int id,int index,Signal signal) {
            lock(gate) {
                if(closed || signal==Signal.None)return;
                var now=Clock();
                var slot=slots[id];var row=history.Lanes[id][index];
                if(signal==Signal.License) {
                    if(now-slot.LastLicense<TimeSpan.FromSeconds(30))return;
                    if(now-slot.LastLicense>TimeSpan.FromMinutes(3)){slot.LastLicense=now;row.Last=signal;return;}
                    signal=Signal.Region;
                }
                if(signal==Signal.Network){Network(id,index,false,0,null);return;}
                row.Updated=now.Ticks;dirty=true;
                if(signal==Signal.Success) {
                    row.Confirm();row.Verified=now.Ticks;row.Confirmed++;
                } else if(signal==Signal.Region || signal==Signal.Models) {
                    if(!row.Cool(signal,now))return;
                    row.Rejected++;row.Verified=0;
                }
                if(row.Confirmed+row.Rejected>=40){row.Confirmed/=2;row.Rejected/=2;}
                row.Last=signal;
                Advance(id,now);
                Log(id,Settings.Labels[index]+"   ·   "+row.Detail(now));
                if(signal==Signal.Models || signal==Signal.Region)slots[id].LastUse=now;
            }
        }
        internal void Network(int id,int index,bool ok,int ms,string probe,int? revision=null) {
            lock(gate) {
                if(closed || !cfg.Managed(id) || (revision.HasValue && revision!=epoch))return;
                var now=Clock();var row=history.Lanes[id][index];
                row.Updated=now.Ticks;dirty=true;
                if(probe!=null){row.Probe=probe;row.Response=ms;}
                if(ok) {
                    row.Pass++;
                    if(probe!=null)row.ProbeFailures=0;
                    else {
                        row.Streak=0;
                        if(ms>0)row.Latency=row.Latency==0?ms:(row.Latency*3+ms)/4;
                    }
                    if(!row.Cooling(now) && row.Last==Signal.Network)row.Last=Signal.None;
                } else if(row.NetworkUntil<=now.Ticks) {
                    row.Fail++;
                    int failures=probe==null?++row.Streak:++row.ProbeFailures;
                    if(failures>=2) {
                        row.Last=Signal.Network;row.ProbeFailures=row.Streak=0;row.Cool(Signal.Network,now);
                        Log(id,Settings.Labels[index]+"   ·   "+row.Detail(now));
                    } else if(failures==1)slots[id].NextProbe=now.AddSeconds(12);
                }
                if(row.Pass+row.Fail>=64){row.Pass/=2;row.Fail/=2;}
                Advance(id,now);
            }
        }
    }
}
