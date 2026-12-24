using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ProxyHub {
    sealed partial class Desk {
        internal void CheckExitRollback() {
            for(int i=0;InFlight && i<100;i++){Tests.Pump();Thread.Sleep(20);}
            var path=Path.Combine(home,"restore.json");
            Tests.Check(!InFlight && !File.Exists(path),"isolated dashboard ready for failed exit");
            jobs.Begin(Work.Refresh);jobs.Begin(Work.Speed);jobs.Begin(Work.Entry);
            Sync();
            Tests.Check(!test.IsEnabled && !check.IsEnabled,"both queued actions initially busy");
            jobs.Current=Work.Idle;
            exiting=true;
            var cancel=new System.ComponentModel.CancelEventArgs();
            Settings.Save(path,new Snapshot {Applied="invalid"});
            bool warned=false;
            try {OnClosing(cancel);}
            catch(InvalidOperationException ex){warned=ex.Message.Contains("无法安全还原系统代理");}
            finally {File.Delete(path);}
            Tests.Check(warned && cancel.Cancel && !ClosingNow && engine.Running,"failed proxy restore cancels exit");
            Tests.Check(test.IsEnabled && check.IsEnabled && jobs.Take()==Work.Idle &&
                (string)check.Content=="测试入口" && Board.TextPart("SpeedText").Text=="上游测速",
                "restore failure resets both buttons without replaying tests");
        }
    }
    public sealed partial class Engine {
        internal static void CheckExitSamples(Settings cfg) {
            using(var engine=new Engine {Smart=new SmartRoute(cfg)}) {
                engine.ConfigureService(cfg);
                var slow=engine.BeginSample();
                var fast=engine.BeginSample();
                var id=Guid.NewGuid().ToString("D");
                const string target="Service0|example.invalid:443";
                fast.Resolve(id,target,new HashSet<int>{7892});
                Tests.Check(engine.Publish(fast) && !engine.Publish(slow) && engine.IsPublished(fast),
                    "late sample cannot replace a newer exit mapping");
                const string empty="{\"connections\":null}";
                var mixed=engine.BeginSample();
                Tests.Check(mixed.Resolve(id,target,new HashSet<int>{7891,7892})==7892,
                    "overlap keeps confirmed connection ID");
                engine.ConfigureService(cfg.Copy());
                Tests.Check(!engine.Publish(mixed) && !engine.IsPublished(fast),"reload invalidates pending samples");
                var fresh=engine.BeginSample();
                engine.Connections(fresh,empty);
                Tests.Check(engine.IsPublished(fresh) && engine.knownExits.Count==0,"fresh empty sample clears old IDs");
                var late=engine.BeginSample();
                engine.Dispose();
                Tests.Check(engine.Connections(late).Length==0 && !engine.Publish(late) && !engine.IsPublished(fresh),
                    "delayed snapshot after shutdown skips core access and publication");
            }
        }
    }
    sealed partial class SmartRoute {
        internal void CheckDrain() {
            var blocked=new TaskCompletionSource<bool>();
            Track(async ()=>{
                await locks[0].WaitAsync().ConfigureAwait(false);
                try {await blocked.Task.ConfigureAwait(false);}
                finally {locks[0].Release();}
            });
            Dispose();Dispose();
            Tests.Check(locks[0].CurrentCount==0 && workers>0,"shutdown holds resources for unfinished tunnel");
            blocked.SetResult(true);
            Tests.Check(SpinWait.SpinUntil(()=>Volatile.Read(ref workers)==0,3000) && locks[0].CurrentCount==1,
                "tunnel releases semaphore before final disposal");
        }
        internal void CheckLimits() {
            var now=DateTime.UtcNow;
            Now=()=>now;
            for(int i=0;i<2048;i++)Remember(i.ToString(),i==0?System.Net.IPAddress.Loopback:null,generation);
            Remember("new",null,generation);
            Tests.Check(cache.Count==1537 && cache.ContainsKey("0"),"retain long-lived direct entries at capacity");
            now=now.AddMinutes(3);
            for(int i=0;i<512;i++)Remember("extra"+i,null,generation);
            Tests.Check(cache.Count==513 && cache.ContainsKey("0"),"evict expired decisions before live ones");
            for(int i=0;i<4096;i++)TripCircuit(i.ToString(),1,now);
            TripCircuit("0",1,now);TripCircuit("new",1,now);
            Tests.Check(circuits.Count==3073 && circuits["0|1"].Strikes==2,"preserve longer circuits and trim in batches");
        }
    }
    partial class Tests {
        static void CheckServices(Settings original,Engine engine,Stub a,Stub b,Stub c,string folder) {
            var cfg=original.Copy();
            cfg.ServiceModes=new int[Services.Names.Length];
            cfg.Rules="@Cursor.exe v2rayN\r\ncursor.sh v2rayN\r\n"+AgRoute.Daily+" v2rayN\r\n"+
                "claude.ai REJECT\r\nopenai.com DIRECT\r\ngithub.com Fast";
            CheckServiceEdges(cfg,folder);
            var planned=cfg.Config(20001,false,"test");
            Check(planned.Contains("PROCESS-NAME,Cursor.exe,Service0") &&
                planned.Contains("DOMAIN-SUFFIX,cursor.sh,Service0") &&
                planned.Contains("DOMAIN-SUFFIX,claude.ai,REJECT") && planned.Contains("DOMAIN-SUFFIX,openai.com,DIRECT"),
                "service rules keep explicit direct and reject actions");
            var other=cfg.Copy();other.ServiceModes[0]=Services.Legacy;
            Check(other.Config(20001,false,"test").Contains("PROCESS-NAME,Cursor.exe,Failoverv2rayN") &&
                cfg.ServiceModes[0]==0,"legacy service policy and deep copy");
            other.Mode=4;
            Check(!other.Config(20001,false,"test").Contains("Service0"),"manual global mode bypasses service selection");
            var book=new ServiceBook(cfg,null);
            var now=DateTime.UtcNow;book.Clock=()=>now;
            Check(book.Candidates(0)[0]==2 && book.Candidates(1)[0]==2,"prior rules seed independent services");
            book.Tick("Clash");
            Check(book.Candidates(Services.Git)[0]==1,"use generic Fast winner when no service evidence exists");
            book.Selected(0,2);
            book.Feedback(0,2,Signal.Account);book.Feedback(0,2,Signal.Quota);
            Check(book.Candidates(0)[0]==2 && book.View(0).Lanes[2].Rate=="—","account/limit errors do not change lines");
            book.Feedback(0,2,Signal.Models);
            book.Network(0,2,true,20,"HTTP 200");
            Check(!book.Candidates(0).Contains(2) && book.Candidates(1)[0]==2,"model failure isolated despite good transport");
            book.Network(0,0,false,0,null);
            Check(book.Candidates(0).Contains(0),"single transport failure tolerated");
            book.Network(0,0,false,0,null);
            Check(book.Candidates(0).SequenceEqual(new[]{1}),"two failures cool line for three minutes");
            book.Feedback(0,1,Signal.Region);
            Check(book.Candidates(0).Length==0,"all cooled does not silently bypass restrictions");
            now=now.AddMinutes(4);
            Check(book.Candidates(0).SequenceEqual(new[]{0}),"timed recovery");
            cfg.ServiceModes[0]=6;book.Configure(cfg);
            Check(book.Candidates(0).SequenceEqual(new[]{2}),"locked service never falls back");
            cfg.ServiceModes[0]=3;book.Configure(cfg);
            Check(book.Candidates(0).First()==0,"preferred line observes cooldown");
            now=now.AddMinutes(31);
            Check(book.Candidates(0).First()==2,"preferred line recovers after cooldown");
            cfg.ServiceModes[0]=0;book.Configure(cfg);
            book.Selected(3,0);
            for(int i=0;i<4;i++)book.Feedback(3,1,Signal.Success);
            Check(book.Candidates(3).First()==0,"short score advantage does not churn");
            now=now.AddSeconds(46);
            Check(book.Candidates(3).First()==1,"sustained score improvement changes future sockets");
            var stamp=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+" [info] ";
            var since=DateTime.Now.AddSeconds(-5);
            Check(ServiceLogs.Classify(0,stamp+"Available models: []",since)==Signal.Models &&
                ServiceLogs.Classify(0,stamp+"Available models: []",since.AddMinutes(1))==Signal.None &&
                ServiceLogs.Classify(0,stamp+"Available models: [] subscription required",since)==Signal.Account,"empty models, stale logs and account gating");
            Check(ServiceLogs.Classify(2,stamp+"generation completed successfully",since)==Signal.Success &&
                ServiceLogs.Classify(3,stamp+"generation started",since)==Signal.None &&
                ServiceLogs.Classify(0,stamp+"prompt generation completed successfully",since)==Signal.None,"strict completion signals only");
            book.Selected(0,2);
            var row=new RouteRow {Index=2,Target="api2.cursor.sh",Chain="Service0",Process="Cursor.exe"};
            book.ObserveSignal(0,Signal.Models,new[]{row,new RouteRow {Index=1,Target=row.Target,Process=row.Process,Chain=row.Chain}});
            Check(book.Candidates(0).Contains(2),"ambiguous exits not attributed");
            book.ObserveSignal(0,Signal.Models,new[]{row});
            Check(!book.Candidates(0).Contains(2),"attributed model error cools only its exit");
            var layers=new ServiceBook(cfg,null);
            layers.Network(0,2,false,0,"连接失败");layers.Network(0,2,true,80,null);
            layers.Network(0,2,false,0,"连接失败");
            Check(!layers.Candidates(0).Contains(2),"a TLS prefix cannot overwrite consecutive endpoint failures");
            var path=Directory.CreateDirectory(Path.Combine(folder,"history-"+Guid.NewGuid().ToString("N"))).FullName;
            var saved=new ServiceBook(cfg,path);
            saved.Feedback(1,2,Signal.Region);saved.Feedback(2,0,Signal.Success);saved.Flush(true);
            var restored=new ServiceBook(cfg,path);
            Check(!restored.Candidates(1).Contains(2) && restored.View(2).Lanes[0].Rate=="100%","persist service learning and cooldown");
            var changed=cfg.Copy();changed.Ports[2]++;
            restored.Configure(changed);
            Check(restored.Candidates(1).Contains(2) && restored.View(2).Lanes[0].Rate=="100%","only changed port loses history");
            var probes=new ServiceBook(cfg,null);
            int calls=0;
            var release=new TaskCompletionSource<EndpointResult>();
            probes.Probe=(s,settings,i)=>{Interlocked.Increment(ref calls);return release.Task;};
            probes.Tick();
            Check(calls==0,"no background probes while unused");
            probes.Candidates(0);probes.Tick();probes.Tick();
            Check(!probes.StartCheck(0,true),"coalesce active checks and manual checks");
            release.SetResult(new EndpointResult("HTTP 200",true,123));
            Check(SpinWait.SpinUntil(()=>!probes.View(0).Busy,3000) && calls==3 &&
                probes.View(0).Lanes.All(x=>x.Rate=="—"),"one probe per line, HTTP success is not model success");

            engine.Reload(cfg);
            Func<int> deliveries=()=>a.Deliveries+b.Deliveries+c.Deliveries;
            int baseline=deliveries(),old=c.Deliveries;
            c.Reply="HTTP/1.1 503 Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";
            Check(SendOnce(cfg.Port,"once.invalid.cursor.sh:443","POST").Contains("503") &&
                deliveries()==baseline+1 && c.Deliveries==old+1,"service POST not replayed on failure");
            c.Reply=null;
            engine.Smart.Book.Feedback(0,2,Signal.Models);
            Check(SendOnce(cfg.Port,"once.invalid.cursor.sh:443","POST").Contains("204") &&
                deliveries()==baseline+2 && c.Deliveries==old+1,"only next Cursor request changes route");
            cfg.ServiceModes[0]=6;
            engine.Reload(cfg);
            Check(SendOnce(cfg.Port,"once.invalid.cursor.sh:443","POST").Contains("204") &&
                deliveries()==baseline+3 && c.Deliveries==old+2,"real core honors service lock");
            c.RejectConnect=true;
            try {SendOnce(cfg.Port,"once.invalid.cursor.sh:443","POST");}catch(IOException) {}
            Check(deliveries()==baseline+3,"locked service cannot fall through to other proxies");
            cfg.ServiceModes[0]=3;
            engine.Reload(cfg);
            engine.Smart.Book.Feedback(0,2,Signal.Success);
            Check(SendOnce(cfg.Port,"once.invalid.cursor.sh:443","POST").Contains("204") &&
                deliveries()==baseline+4 && c.Deliveries==old+2,"unavailable service preference falls back with exactly one delivery");
            c.RejectConnect=false;
            engine.Reload(original);
        }
        static void CheckServiceEdges(Settings cfg,string folder) {
            var packages=Path.Combine(folder,"packages");
            foreach(string family in new[]{"OpenAI.ChatGPT_x","OpenAI.ChatGPT-Desktop_y","OpenAI.Codex_z",
                "OpenAI.CodexPrimaryRuntime_x","OpenAI.ChatGPT-DesktopPreview_y","OpenAI.ChatGPTExtra_z"})
                Directory.CreateDirectory(Path.Combine(packages,family));
            var chat=ServiceLogs.DesktopPackages(packages,false).Select(Path.GetFileName).ToArray();
            Check(chat.Length==2 && chat.Contains("OpenAI.ChatGPT_x") && chat.Contains("OpenAI.ChatGPT-Desktop_y"),
                "discover both ChatGPT families and exclude similarly named packages");
            Check(ServiceLogs.DesktopPackages(packages,true).Select(Path.GetFileName).Single()=="OpenAI.Codex_z",
                "exclude runtime packages from Codex diagnostics");
            Engine.CheckExitSamples(cfg);
            var instant=DateTimeOffset.UtcNow;
            var since=instant.LocalDateTime.AddSeconds(-2);
            const string failure=" [warn] Available models: []";
            foreach(var time in new[]{instant.UtcDateTime.ToString("O"),instant.ToOffset(TimeSpan.FromHours(-4)).ToString("O"),
                instant.ToOffset(TimeSpan.FromMinutes(330)).ToString("yyyy-MM-dd HH:mm:ss,fffzzz"),
                instant.ToString("yyyy-MM-ddTHH:mm:ss.fffffff")+"00Z"}) {
                Check(ServiceLogs.Classify(0,time+failure,since)==Signal.Models,"parse full diagnostic time "+time);
            }
            Check(ServiceLogs.Classify(0,instant.AddMinutes(-3).ToString("O")+failure,since)==Signal.None &&
                ServiceLogs.Classify(0,instant.AddMinutes(3).ToString("O")+failure,since)==Signal.None &&
                ServiceLogs.Classify(0,instant.ToString("yyyy-MM-ddTHH:mm:ss")+"+zz"+failure,since)==Signal.None,
                "reject stale, future and malformed timestamps");
            var now=instant.UtcDateTime;
            var book=new ServiceBook(cfg,null){Clock=()=>now};
            book.Selected(0,1);
            var agent=new RouteRow {Index=1,Target="api2.cursor.sh",Process="CURSOR-AGENT.exe",Chain="Service0"};
            var other=new RouteRow {Index=2,Target=agent.Target,Process="Cursor.exe",Chain=agent.Chain};
            book.ObserveSignal(0,Signal.Models,new[]{agent,other});
            Check(book.Candidates(0).Contains(1),"mixed Cursor subprocess exits remain uncertain");
            book.ObserveSignal(0,Signal.Models,new[]{agent});
            Check(!book.Candidates(0).Contains(1),"Cursor agent attributed to matching active lane");
            var codex=new RouteRow {Index=2,Target="api.openai.com",Process="codex.exe",Chain="Service3"};
            book.Selected(3,2);
            book.ObserveSignal(3,Signal.Region,new[]{codex});
            Check(book.Candidates(3).Contains(2),"ChatGPT logs cannot penalize Codex");
            book.ObserveSignal(3,Signal.Region,new[]{codex},true);
            Check(!book.Candidates(3).Contains(2),"Codex diagnostics require Codex connection");
            Check(Services.IsAgServer(@"C:\Apps\Antigravity\bin\language_server.exe") &&
                !Services.IsAgServer(@"C:\Other\language_server.exe"),"warm only a verified Antigravity language server");
            book.Feedback(0,0,Signal.Region);book.Feedback(0,0,Signal.Models);
            book.Network(0,0,false,0,null);book.Network(0,0,false,0,null);
            book.Network(0,2,false,0,null);book.Network(0,2,false,0,null);
            book.Feedback(0,2,Signal.Quota);
            var lane=book.View(0).Lanes[0];
            Check(lane.Until==now.AddMinutes(30).Ticks && lane.ModelsUntil==now.AddMinutes(10).Ticks &&
                lane.NetworkUntil==now.AddMinutes(3).Ticks && lane.Detail(now).Contains("地区"),"independent overlapping cooldowns keep longest deadline");
            Check(book.Candidates(0).Length==0,"mixed cooldowns pause service");
            int oldEpoch;book.Candidates(0,out oldEpoch);
            book.ResetNetwork();
            book.Network(0,2,false,0,null,oldEpoch);
            book.Network(0,2,false,0,null,oldEpoch);
            Check(book.View(0).Lanes[2].NetworkUntil==0,"late tunnel callbacks cannot reapply network cooldown");
            Check(book.Candidates(0).SequenceEqual(new[]{2}) && book.View(0).Lanes[0].NetworkUntil==0 &&
                book.View(0).Lanes[2].Last==Signal.Quota,"reset network even after quota signal, preserve business cooldowns");
            book.Feedback(0,0,Signal.Success);
            Check(book.View(0).Lanes[0].Until==0 && book.View(0).Lanes[0].Strikes==0,"manual success releases all cooldown causes");
            var old=new ServiceLane {Until=now.AddMinutes(6).Ticks,Strikes=2,Last=Signal.Network};
            old.Migrate();old.ResetNetwork();
            Check(old.Until==0 && old.NetworkStrikes==0,"recover legacy network cooldown");
            old=new ServiceLane {Until=now.AddMinutes(10).Ticks,Strikes=1,Last=Signal.Models};
            old.Migrate();old.ResetNetwork();
            Check(old.ModelsUntil==now.AddMinutes(10).Ticks && old.Cooling(now),"preserve legacy model cooldown");
            old=new ServiceLane {Until=now.AddMinutes(5).Ticks,Strikes=1,Last=Signal.Quota};
            old.Migrate();old.ResetNetwork();
            Check(old.Cooling(now) && !old.Detail(now).Contains("地区"),"unknown legacy cause neither erased nor labeled as region");
            var control=new ServiceBook(cfg,null){Clock=()=>now};
            foreach(var b in new[]{book,control}) {
                b.Selected(2,0);
                for(int n=0;n<4;n++)b.Feedback(2,1,Signal.Success);
            }
            for(int n=0;n<46;n++){book.View(2);now=now.AddSeconds(1);}
            Check(control.Candidates(2).First()==1 && book.Candidates(2).SequenceEqual(control.Candidates(2)),
                "lead duration independent of opening health view");
            var directory=Directory.CreateDirectory(Path.Combine(folder,"manual-"+Guid.NewGuid().ToString("N"))).FullName;
            var saved=new ServiceBook(cfg,directory);
            saved.Feedback(0,0,Signal.Region);saved.Feedback(0,0,Signal.Models);saved.QueueFlush();
            Check(SpinWait.SpinUntil(()=>File.Exists(Path.Combine(directory,"service-health.json")),3000),
                "manual feedback saved before poll or shutdown");
            var restored=new ServiceBook(cfg,directory);
            restored.ResetNetwork();
            Check(restored.View(0).Lanes[0].ModelsUntil>0 && restored.View(0).Lanes[0].RegionUntil>0,
                "persist overlapping business cooldowns");
            var probes=new ServiceBook(cfg,null){Clock=()=>now};
            var hold=new TaskCompletionSource<EndpointResult>();
            int calls=0;
            probes.Probe=(id,settings,i)=>{Interlocked.Increment(ref calls);return hold.Task;};
            probes.Candidates(0);probes.Tick();
            Check(SpinWait.SpinUntil(()=>calls==3,3000),"one in-flight endpoint check per line");
            probes.ResetNetwork();probes.Tick();
            hold.SetResult(new EndpointResult("old",false));
            Check(SpinWait.SpinUntil(()=>!probes.View(0).Busy,3000) && probes.View(0).Lanes.All(x=>x.Fail==0),
                "discard measurements from old network");
            probes.Tick();
            Check(calls==3,"reset honors existing probe interval");
            now=now.AddSeconds(16);probes.Tick();probes.Tick();
            Check(SpinWait.SpinUntil(()=>!probes.View(0).Busy,3000) && calls==6,"one follow-up batch for active service only");
            var stop=new ServiceBook(cfg,null);
            var pending=new TaskCompletionSource<EndpointResult>();
            calls=0;
            stop.Probe=(id,settings,i)=>{Interlocked.Increment(ref calls);return pending.Task;};
            stop.StartCheck(0,true);stop.StartCheck(1,true);
            Check(SpinWait.SpinUntil(()=>calls==3,3000),"shared measurement budget");
            stop.Flush(true);pending.SetResult(new EndpointResult("late",true));
            Check(SpinWait.SpinUntil(()=>!stop.View(0).Busy && !stop.View(1).Busy,3000) && calls==3 && !stop.StartCheck(0,true),
                "close disarms queued probes and drains existing work");
            var queue=new Desk.WorkQueue();
            queue.Begin(Desk.Work.Speed);queue.Begin(Desk.Work.Speed);queue.Begin(Desk.Work.Entry);queue.Begin(Desk.Work.Entry);
            Check(queue.Take()==Desk.Work.Entry && queue.Take()==Desk.Work.Idle,"coalesce repeated tray and button actions");
            queue.Pending=cfg;queue.Begin(Desk.Work.Entry);queue.Reset();
            Check(queue.Pending==cfg && !queue.Testing && !queue.Checking && queue.Take()==Desk.Work.Idle,
                "cancel queued tests without losing pending settings");
            using(var smart=new SmartRoute(cfg)) {
                smart.CheckLimits();
                smart.Book.Network(0,1,false,0,null);smart.Book.Network(0,1,false,0,null);
                smart.Book.Feedback(0,2,Signal.Region);smart.Clear();
                Check(smart.Book.Candidates(0).Contains(1) && !smart.Book.Candidates(0).Contains(2),"route cache reset reaches service health");
                smart.CheckDrain();
            }
        }
        static void CheckHealthWindow(string folder) {
            var cfg=new Settings {ServiceModes=new int[5],Ports=new[]{7891,7892,7893}};
            var book=new ServiceBook(cfg,null);
            book.Feedback(0,2,Signal.Models);book.Feedback(1,2,Signal.Success);
            book.Network(0,1,true,128,"HTTP 200");book.Network(0,0,true,216,"HTTP 404");
            var page=new HealthDialog(book,cfg,true) {ShowActivated=false,Opacity=0,Left=-4000,Top=-4000,WindowStartupLocation=WindowStartupLocation.Manual};
            page.Show();
            foreach(int n in new[]{96,120,144,168,192}){renderDpi=n;CheckLayout(page,n,folder);}
            renderDpi=120;
            SaveView(page,folder,"health");
            page.ApplyLook(false);SaveView(page,folder,"health-light");
            Click(ActionFor(page,"换线记录"));page.UpdateLayout();
            Check(Elements<TextBox>(page.View).Any(e=>e.IsVisible && e.Text.Contains("Cursor")),"service events displayed");
            Click(ActionFor(page,"线路详情"));Click(ActionFor(page,"Antigravity"));
            Check(Elements<ComboBox>(page.View).Count()==5,"independent service policies");
            page.Close();
        }
    }
}
