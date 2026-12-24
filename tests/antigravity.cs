using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace ProxyHub {
    public sealed partial class Engine {
        internal void SimulateDenial(string folder) {
            ag.Log=new AgLog(Path.Combine(folder,"unused.log"));
            ag.NextCheck=DateTime.Now.AddHours(1);
            ag.Sample(new[]{2,2,2},DateTime.Now);
            ag.Observe(AgLog.Event.Region,DateTime.Now);
        }
    }
    static class AgTests {
        static void Assert(bool ok,string note) {
            if(!ok)throw new Exception("Antigravity "+note);
            Console.WriteLine("PASS Antigravity "+note);
        }
        internal static void Run(string folder) {
            var cfg=new Settings();
            var json=cfg.Config(21000);
            Assert(json.Contains("DOMAIN,"+AgRoute.Daily+",Antigravity") &&
                json.Contains("DOMAIN,"+AgRoute.License+",Antigravity") && !json.Contains("DOMAIN-SUFFIX,googleapis.com,"),"exact domains only");
            cfg.Mode=4;Assert(!cfg.Config().Contains(AgRoute.Group),"manual mode bypass");
            cfg.Mode=0;cfg.Rules="example.com Antigravity";
            try {cfg.Config();throw new InvalidOperationException("invalid service rule accepted");}
            catch(Exception e){Assert(e.Message.Contains("API"),"reject unrelated targets");}
            var now=DateTime.Now;
            var ag=new AgRoute();
            ag.Select(1,now,"initial");
            ag.Sample(new[]{2,2,2},now);
            Assert(ag.Choose(1,now)==1,"keep working port regardless of general delays");
            ag.Observe(AgLog.Event.Region,now);
            Assert(ag.Choose(1,now)==2 && ag.Until[1]>now,"service rejection switches to v2rayN");
            ag.Select(2,now,"fallback");
            ag.Sample(new[]{2,2,0},now);
            Assert(ag.Choose(1,now)==2,"ignore single timeout");
            ag.Sample(new[]{2,2,0},now.AddSeconds(15));
            Assert(ag.Choose(1,now.AddSeconds(16))==0,"skip cooled routes");
            ag.Select(0,now,"last");
            ag.Observe(AgLog.Event.License,now);ag.Observe(AgLog.Event.License,now);
            Assert(!ag.Pending,"deduplicate license errors");
            ag.Observe(AgLog.Event.License,now.AddMinutes(1));
            Assert(ag.Choose(1,now.AddMinutes(1))==-1,"no loop when all failed");
            ag.Sample(new[]{2,2,2},now.AddMinutes(31));
            Assert(ag.Choose(1,now.AddMinutes(31))==1,"expired cooldown");
            string prefix="ERROR: logging before google.Init: E"+now.ToString("MMdd HH:mm:ss")+".150301    123 errorreport.go:282] agent executor error: ";
            string error=prefix+"transport error (InvalidArgument, HTTP 400): User location is not supported for the API use.";
            var since=now.AddSeconds(-5);
            Assert(AgLog.Classify(prefix+"HTTP 403 permission denied",since)==AgLog.Event.None &&
                AgLog.Classify(prefix+"HTTP 429 quota",since)==AgLog.Event.None &&
                AgLog.Classify(error,now.AddSeconds(3))==AgLog.Event.None,"ignore auth, quota and late reports");
            string file=Path.Combine(folder,"service-test.log");
            File.WriteAllText(file,error+"\n");
            var log=new AgLog(file);
            File.AppendAllText(file,error);
            Assert(log.Read(since)==AgLog.Event.None,"ignore history and partial lines");
            File.AppendAllText(file,"\n");
            Assert(log.Read(since)==AgLog.Event.Region && log.Read(since)==AgLog.Event.None,"consume denial once");
            File.WriteAllText(file,"W"+now.ToString("MMdd HH:mm:ss")+".123456   1 aicode_fallback.go:117] fetch_config failed code 403 location is not eligible\n");
            Assert(log.Read(since)==AgLog.Event.License,"log rotation");
            File.Delete(file);
            var item=new Map {{"metadata",new Map{{"host",AgRoute.Daily},{"destinationPort","443"}}},{"chains",new[]{"Clash",AgRoute.Group}},{"rule","Domain"}};
            var route=Engine.Describe(item,cfg,new Dictionary<string,HashSet<int>>(),@"C:\Apps\Antigravity\bin\language_server.exe");
            Assert(route.Managed && route.IsAg && route.Index==1 && route.Exit.Contains("7892"),"report actual exit");
            Assert(!Engine.Describe(item,cfg,new Dictionary<string,HashSet<int>>(),@"C:\Other\language_server.exe").IsAg,"ignore unrelated processes");
            item["chains"]=new[]{"AutoDirect"};
            Assert(Engine.Describe(item,cfg,new Dictionary<string,HashSet<int>>{{"AutoDirect|"+AgRoute.Daily+":443",new HashSet<int>{7891}}},null).Exit.Contains("7891"),"report AutoDirect fallback");
            var exits=new Dictionary<string,HashSet<int>> {
                {"AutoDirect|"+AgRoute.Daily+":443",new HashSet<int>{7891}},
                {"Service1|"+AgRoute.Daily+":443",new HashSet<int>{7892}}
            };
            var sample=new Engine.ExitSample(new Dictionary<Guid,Tuple<string,int>>(),null,cfg,1);
            item["id"]=Guid.NewGuid().ToString("D");item["chains"]=new[]{"Service1"};
            Assert(Engine.Describe(item,cfg,exits,null,sample).Index==1,"isolate adapter scopes for same host");
            var mixed=new Engine.ExitSample(sample.Known,null,cfg,2);
            exits["Service1|"+AgRoute.Daily+":443"].Add(7891);
            Assert(Engine.Describe(item,cfg,exits,null,mixed).Index==1,"stable core connection ID keeps known exit");
            item["id"]=Guid.NewGuid().ToString("D");
            var unknown=Engine.Describe(item,cfg,exits,null,mixed);
            Assert(unknown.Index<0 && unknown.Exit.Contains("7891/7892"),"unseen mixed exit remains unassigned");
        }
    }
}
