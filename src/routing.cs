using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ProxyHub {
    public sealed class Settings {
        public static readonly string[] Names = { "Phantom", "Clash", "v2rayN" };
        public static readonly string[] Labels = { "Phantom", "Clash Verge", "v2rayN" };
        public static readonly string[] Modes = { "智能分流", "最低延迟", "故障转移", "负载均衡", "手动锁定" };
        public static readonly string[] Targets = {"Phantom", "Clash", "v2rayN", "Fast", "Balance", "DIRECT", "REJECT", AgRoute.Group};
        public const int DefaultPort=7890;
        public int Port = DefaultPort;
        public int[] Ports = { 7891, 7892, 7903 };
        [ScriptIgnore] public string StartupNote;
        public int PortRevision=2;
        public string[] Protocols = { "http", "socks5", "socks5" };
        public int Mode = 0, Preferred = 0;
        public int AgPreferred=1;
        public bool WatchAntigravity;
        public int[] ServiceModes;
        public bool ServiceDiagnostics=true;
        internal bool Managed(int id) {
            return id>=0 && Mode==0 && ServiceModes!=null && ServiceModes[id]!=Services.Legacy;
        }
        public string Rules = String.Join("\r\n", new [] {
            "openai.com Phantom", "chatgpt.com Phantom", "oaistatic.com Phantom",
            "oaiusercontent.com Phantom", "anthropic.com v2rayN", "claude.ai v2rayN",
            "claude.com v2rayN", "gemini.google.com Clash", "generativelanguage.googleapis.com Clash",
            "daily-cloudcode-pa.googleapis.com Antigravity", "cloudcode-pa.googleapis.com Antigravity",
            "aicode.googleapis.com Antigravity",
            "github.com Fast", "githubusercontent.com Fast", "cn DIRECT",
            "@Cursor.exe Phantom", "@claude.exe v2rayN", "@codex.exe Phantom" });
        public string TestUrl = "https://www.gstatic.com/generate_204";
        public int Interval = 60;
        public bool DirectFirst=true;
        public int DirectTimeout=2000;
        [ScriptIgnore]
        public bool UseSmart {get{return Mode==0 && DirectFirst;}}
        [ThreadStatic] static JavaScriptSerializer json;
        static JavaScriptSerializer Json {
            get {
                if (json == null) json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                return json;
            }
        }
        public static string Encode(object value) { return Json.Serialize(value); }
        public static T Decode<T>(string value) { return Json.Deserialize<T>(value); }
        public Settings Copy() {
            var copy=(Settings)MemberwiseClone();
            if(ServiceModes!=null)copy.ServiceModes=(int[])ServiceModes.Clone();
            copy.Ports=(int[])Ports.Clone();
            copy.Protocols=(string[])Protocols.Clone();
            return copy;
        }

        public static Settings Load(string file) {
            if(!File.Exists(file)) return FirstRun.Defaults();
            string raw=File.ReadAllText(file);
            var current=Decode<Settings>(raw);
            bool legacy=!Decode<Dictionary<string,object>>(raw).ContainsKey("PortRevision");
            if((legacy && current.Port==17890) || (current.PortRevision<2 && current.Port==7890)) {
                // Preserve the pre-swap migration for installations still using Phantom on 7890.
                current.Port=7891;
                if(current.Ports.SequenceEqual(new []{7890,7891,7892}) ||
                   current.Ports.SequenceEqual(new []{7901,7902,7903})) current.Ports=new[]{7890,7892,7903};
                else {
                    int conflict=Array.IndexOf(current.Ports,current.Port);
                    if(conflict>=0) current.Ports[conflict]=Enumerable.Range(7901,4).First(p=>!current.Ports.Contains(p));
                }
            }
            current.PortRevision=2;
            current.Config();
            return current;
        }

        public static void Save(string file, object value) {WriteJson(file,Encode(value));}
        internal static void WriteJson(string file,string json) {
            string temp=file+"."+Guid.NewGuid().ToString("N")+".new";
            byte[] contents=Encoding.UTF8.GetBytes(json);
            bool created=false;
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    stream.Write(contents,0,contents.Length);
                }
                if(File.Exists(file))File.Replace(temp,file,null);
                else File.Move(temp,file);
                created=false;
            } finally {
                if(created) {
                    try {File.Delete(temp);} catch(IOException) {} catch(UnauthorizedAccessException) {}
                }
            }
        }

        internal const string SkyAddress="127.0.0.2", SkyInbound="ProxyHubSkydive";
        public string Config(int adapterPort=0,bool sky=false,string adapterKey=null) {
            if(ServiceModes!=null && (ServiceModes.Length!=Services.Names.Length || ServiceModes.Any(n=>n<0 || n>Services.Legacy)))
                throw new Exception("请检查服务选线策略。");
            if(DirectTimeout<500 || DirectTimeout>5000) throw new Exception("直连超时请设在 500–5000 毫秒之间。");
            if (Mode < 0 || Mode >= Modes.Length || Preferred < 0 || Preferred >= Names.Length ||
                AgPreferred < 0 || AgPreferred >= Names.Length ||
                Ports == null || Ports.Length != 3 || Protocols == null || Protocols.Length != 3 ||
                Protocols.Any(x => x != "http" && x != "socks5")) throw new Exception("请检查模式和上游协议。");
            int[] all = Ports.Concat(new [] { Port }).ToArray();
            if (all.Distinct().Count() != 4 || all.Any(x => x < 1 || x > 65535))
                throw new Exception("入口和三个上游端口必须各不相同，且在 1 到 65535 之间。");
            Uri uri;
            if (!Uri.TryCreate(TestUrl, UriKind.Absolute, out uri) ||
                (uri.Scheme != "https" && uri.Scheme != "http") || uri.UserInfo != "" || uri.Query != "" ||
                uri.Fragment != "" || TestUrl.Length > 240 || Interval < 15 || Interval > 3600)
                throw new Exception("请使用不含账号、查询参数和片段的 HTTP(S) 测速地址，间隔 15 至 3600 秒。");

            if(sky && (all.Any(p=>p==34010 || p==34011) || Protocols.Any(p=>p!="socks5")))
                throw new InvalidOperationException("Skydive 托管需要三条 SOCKS5 线路，入口和上游应避开 34010、34011。");
            var proxies = Names.Select((n,i) => (object)new { name=n, type=Protocols[i], server="127.0.0.1", port=Ports[i], udp=sky }).ToList();
            bool adaptive=adapterPort>0 && !String.IsNullOrEmpty(adapterKey);
            bool smart=UseSmart && adaptive;
            if(adaptive) {
                if(all.Contains(adapterPort))throw new Exception("内部端口冲突，请重新启动。");
                Action<string,string> adapter=(name,user)=>proxies.Add(new {name=name,type="socks5",
                    server="127.0.0.1",port=adapterPort,udp=false,username=user,password=adapterKey});
                for(int i=0;i<Services.Names.Length;i++)if(Managed(i))adapter("Service"+i,"s"+i);
                if(smart)adapter("AutoDirect","auto");
                adapter("FailoverFast","fast");
                for(int i=0;i<Names.Length;i++)adapter("Failover"+Names[i],"p"+i);
            }
            var groups = new List<object>();
            groups.Add(new {name="Fast", type="url-test", proxies=Names, url=TestUrl, interval=Interval,
                lazy=false, timeout=5000, tolerance=50 });
            groups.Add(new {name="Balance", type="load-balance", strategy="consistent-hashing",
                proxies=Names, url=TestUrl, interval=Interval, lazy=false, timeout=5000});
            foreach (string n in Names) {
                var order = new [] { n }.Concat(Names.Where(k => k != n)).ToArray();
                groups.Add(new {name="Prefer"+n, type="fallback", proxies=order, url=TestUrl,
                    interval=Interval, timeout=5000, lazy=false});
            }
            var rules = new List<string> {
                "DOMAIN,localhost,DIRECT", "DOMAIN-SUFFIX,local,DIRECT",
                "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve", "IP-CIDR6,::1/128,DIRECT,no-resolve",
                "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve", "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
                "IP-CIDR,172.16.0.0/12,DIRECT,no-resolve"
            };
            // The managed relay supports UDP. Only the ordinary TCP entry needs QUIC fallback.
            if(!sky)rules.Add("AND,((NETWORK,UDP),(DST-PORT,443)),REJECT");
            var covered=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string,string,int> serviceRule=(match,target,id)=>{
                if(sky) {
                    int policy=ServiceModes[id];
                    if(Services.Locked(policy))target=Names[policy-4];
                    else if(policy>0)target="Prefer"+Names[policy-1];
                    else if(target==AgRoute.Group)target="Prefer"+Names[AgPreferred];
                    rules.Add("AND,((NETWORK,UDP),("+match+")),"+target);
                }
                rules.Add(match+",Service"+id);
            };
            int row = 0;
            foreach (string line in (Rules ?? "").Split('\n')) {
                row++;
                if (line.Trim() == "" || line.TrimStart().StartsWith("#")) continue;
                var fields = Regex.Split(line.Trim(), @"\s+");
                string key = fields[0];
                bool proc = key.StartsWith("@");
                if (fields.Length != 2 || !Targets.Contains(fields[1]) ||
                    !Regex.IsMatch(key, proc ? @"(?i)^@[a-z0-9_.+-]+\.exe$" : @"(?i)^[a-z0-9-]+(\.[a-z0-9-]+)*$"))
                    throw new Exception("第 " + row + " 行规则无效。格式示例  chatgpt.com Phantom");
                if(fields[1]==AgRoute.Group && !AgRoute.IsHost(key))
                    throw new Exception("第 "+row+" 行只能将 Antigravity API 域名指向专用组。");
                string dest = Names.Contains(fields[1]) ? "Prefer"+fields[1] : fields[1];
                if(Mode==0) {
                    // The OS sees the relay process. Preserve the original rule order
                    // using a named inbound on the same port, never the helper's name.
                    string match=proc?"PROCESS-NAME,"+key.Substring(1):
                        (dest==AgRoute.Group?"DOMAIN,":"DOMAIN-SUFFIX,")+key;
                    if(sky && String.Equals(key,"@Skydive.exe",StringComparison.OrdinalIgnoreCase))
                        rules.Add("IN-NAME,"+SkyInbound+","+dest);
                    covered.Add(key);
                    int id=Services.MatchKey(key);
                    if(adaptive && Managed(id) && (Names.Contains(fields[1]) || dest=="Fast" || dest==AgRoute.Group)) {
                        serviceRule(id==Services.Ag?"DOMAIN,"+key:match,dest,id);
                        continue;
                    }
                    if(adaptive && (Names.Contains(fields[1]) || dest=="Fast")) {
                        if(sky)rules.Add("AND,((NETWORK,UDP),("+match+")),"+dest);
                        dest="Failover"+fields[1];
                    }
                    rules.Add(match+","+dest);
                }
            }
            if(adaptive)for(int id=0;id<Services.Names.Length;id++)if(Managed(id))
                foreach(string key in Services.Keys[id])if(!covered.Contains(key))
                    serviceRule(key.StartsWith("@")?"PROCESS-NAME,"+key.Substring(1):
                        (id==Services.Ag?"DOMAIN,":"DOMAIN-SUFFIX,")+key,"Fast",id);
            if(rules.Any(r=>r.EndsWith(","+AgRoute.Group,StringComparison.Ordinal)))
                groups.Add(new {name=AgRoute.Group,type="select",proxies=AgRoute.Order(AgPreferred).Select(i=>Names[i]).ToArray()});
            // The direct-first adapter only speaks TCP. Unknown relay destinations
            // use a proxy group even when they arrive as an IP address.
            if(sky)rules.Add("IN-NAME,"+SkyInbound+","+DefaultRoute());
            string fallback=DefaultRoute();
            if(adaptive && Mode==2)fallback="Failover"+Names[Preferred];
            if(adaptive && (Mode==0 || Mode==1))fallback="FailoverFast";
            if(sky)rules.Add("NETWORK,UDP,"+DefaultRoute());
            rules.Add("MATCH," + (smart?"AutoDirect":fallback));
            var config = new Dictionary<string,object> {
                {"mixed-port", Port}, {"allow-lan", false}, {"bind-address","127.0.0.1"},
                {"mode","rule"}, {"log-level","silent"}, {"find-process-mode",rules.Any(r=>r.Contains("PROCESS-NAME,"))?"strict":"off"},
                {"profile", new Dictionary<string,bool>{{"store-selected",false}}},
                {"proxies",proxies}, {"proxy-groups",groups}, {"rules",rules}
            };
            if(sky)config["listeners"]=new[]{new { name=SkyInbound,type="socks",listen=SkyAddress,port=Port,udp=true }};
            string json=Encode(config);
            if (Encoding.UTF8.GetByteCount(json) > 21000) throw new Exception("配置过长，请精简分流规则。");
            return json;
        }
        public string DefaultRoute() {
            if (Mode == 2) return "Prefer" + Names[Preferred];
            if (Mode == 3) return "Balance";
            if (Mode == 4) return Names[Preferred];
            return "Fast";
        }
    }
}
