using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MenuItem=System.Windows.Controls.MenuItem;
using Microsoft.Win32;
using WButton=System.Windows.Controls.Button;

namespace ProxyHub {
    static class Program {
        internal static string DataDirectory() {
#if PROXYHUB_PORTABLE
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data");
#else
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProxyHub");
#endif
        }
        [STAThread]
        public static void Main(string[] args) {
            if(args.Length>0 && args[0]==ProcessRelay.Argument) {
                Environment.ExitCode=ProcessRelay.Worker(args);
                return;
            }
            bool first;
            using (var one = new Mutex(true,@"Local\proxy-hub-desktop",out first)) {
                if (!first) { MessageBox.Show(Brand.Name+" 已在运行，请从通知区域打开。",Brand.Name);return; }
                string home=DataDirectory();
                try {
                    Directory.CreateDirectory(home);
                    var app=Surface.CreateApplication();
                    var desk=new Desk(home,args.Contains("--tray"),null,args.Contains("--process-proxy"));
                    app.MainWindow=desk;
                    app.SessionEnding+=delegate {desk.EndSession();};
                    if(args.Contains("--tray"))new WindowInteropHelper(desk).EnsureHandle();
                    else desk.Show();
                    app.Run();
                } catch(Exception ex) { Environment.ExitCode=1;MessageBox.Show(ex.Message,Brand.Name); }
            }
        }
    }

    sealed partial class Desk : Surface {
        const int ActivePollMs=3000, IdlePollMs=10000;
        readonly string home,config;
        readonly SystemProxy proxy;
        readonly ProcessRelay processRelay;
        internal readonly Dashboard Board;
        IDisposable trafficWatch;
        long lastPush;
        int trafficGeneration, tripped;
        readonly WButton processButton;
        readonly MenuItem processMenu;
        bool processDialogOpen,processActive;
        bool startingRelay,showRelay;
        string relayIssue;
        readonly TaskScheduler ui;
        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(ActivePollMs)};
        readonly Tray tray;
        readonly WButton theme;
        readonly MenuItem themeMenu;
        readonly WButton test,toggle,options,check,clear;
        readonly System.Windows.Controls.CheckBox priority;

        static readonly string[] apps={@"Phantom\phantom.exe",@"Clash Verge\clash-verge.exe",@"v2rayN\v2rayN.exe"};
        static void OpenClient(int index) {
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),apps[index]);
            string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"clients.local.json");
            if(File.Exists(file)) {
                var paths=Settings.Decode<Dictionary<string,string>>(File.ReadAllText(file));
                string custom;
                if(paths.TryGetValue(Settings.Names[index],out custom))path=custom;
            }
            if(!File.Exists(path) || !Path.IsPathRooted(path) || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                throw new Exception("找不到客户端。请手动启动，或在程序旁的 clients.local.json 中指定安装路径。");
            Process.Start(new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path)});
        }
        Settings cfg;
        Engine engine;
        internal enum Work {Idle,Apply,Refresh,Speed,Entry}
        internal sealed class WorkQueue {
            internal Work Current;
            internal Settings Pending;
            bool speed,entry;
            internal bool Testing {get{return speed || Current==Work.Speed;}}
            internal bool Checking {get{return entry || Current==Work.Entry;}}
            internal bool Begin(Work work) {
                if(Current==Work.Idle){Current=work;return true;}
                if(work==Work.Speed && !Testing)speed=true;
                if(work==Work.Entry && !Checking)entry=true;
                return false;
            }
            internal void Reset() {Current=Work.Idle;speed=entry=false;}
            internal Work Take() {
                if(entry){entry=false;return Work.Entry;}
                if(speed){speed=false;return Work.Speed;}
                return Work.Idle;
            }
        }
        readonly WorkQueue jobs=new WorkQueue();
        bool applying {get{return jobs.Current==Work.Apply;}}
        bool polling {get{return !applying && jobs.Current!=Work.Idle;}}
        bool exiting,waitingForPort;
        bool[] listeners;
        int failures,stateEpoch;
        bool proxyOwned;
        string proxyDesc="系统代理未启用";
        long lastUpBytes,lastDownBytes,lastRateTicks,upRate,downRate;
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        bool InFlight {get{return jobs.Current!=Work.Idle || startingRelay;}}

        public Desk(string folder,bool minimized,string testKey=null,bool showProcessProxy=false) : base(Brand.Name,Dashboard.DesignWidth,Dashboard.DesignHeight) {
            ui=TaskScheduler.FromCurrentSynchronizationContext();
            home=folder;config=Path.Combine(home,"settings.json");proxy=new SystemProxy(home,testKey);
            processRelay=new ProcessRelay(home);
            string startupKey=testKey??RunKey;
            proxy.Restore();
            cfg=Settings.Load(config);
            if(cfg.ServiceModes==null) {
                cfg.ServiceModes=new int[Services.Names.Length];
                if(cfg.WatchAntigravity)cfg.ServiceModes[Services.Ag]=Services.Legacy;
            }
            proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);

            Board=new Dashboard();
            Mount(Board.Root);
            Board.Drag=delegate {MoveFromHeader(false);};
            Board.SystemMenu=delegate {MoveFromHeader(true);};
            Board.Bind("Close",Close);
            Board.Bind("Minimize",delegate {WindowState=WindowState.Minimized;});
            Board.Bind("Copy",delegate {
                string address=Board.TextPart("Endpoint").Text;
                try {Clipboard.SetText(address);Board.Write("Diagnostic","已复制本机入口 "+address);}
                catch(Exception ex){Warn(ex.Message);}
            });
            theme=Board.Bind("Theme",ChangeTheme);
            options=Board.Bind("Settings",delegate {
                var o=new Options(cfg,Amber);
                if(ShowPanel(o))Apply(o.Result);
            });
            for(int i=0;i<5;i++) {
                int k=i;
                Board.Modes[i].Click+=delegate {Change(k,cfg.Preferred);};
            }
            Board.PickPreferred=k=>Change(cfg.Mode,k);
            test=Board.Bind("Speed",TestLines);
            for(int i=0;i<3;i++) {
                int k=i;
                Board.Locks[i].Click+=delegate {Change(4,k);};
                Board.Launch[i].Click+=delegate {try {OpenClient(k);} catch(Exception ex){Warn(ex.Message);}};
            }
            priority=Board.Part<System.Windows.Controls.CheckBox>("Priority");
            priority.Click+=delegate {
                var next=cfg.Copy();next.DirectFirst=priority.IsChecked==true;Apply(next);
            };
            clear=Board.Bind("Clear",delegate {
                if(engine!=null)engine.ClearCache();
                tripped=0;
                Board.Write("Diagnostic","已清除直连缓存与网络冷却，保留地区和模型限制。");
            });
            processButton=Board.Bind("Relay",OpenProcessDialog);
            check=Board.Bind("Check",delegate {Poll(false,true);});
            var launch=Board.Part<System.Windows.Controls.CheckBox>("Autostart");
            using(var k=Registry.CurrentUser.OpenSubKey(startupKey))
                launch.IsChecked=k!=null && (k.GetValue("ProxyHub") as string)==StartupCommand;
            launch.Click+=delegate {
                try {
                    using(var k=Registry.CurrentUser.CreateSubKey(startupKey)) {
                        if(launch.IsChecked==true)k.SetValue("ProxyHub",StartupCommand);
                        else k.DeleteValue("ProxyHub",false);
                    }
                } catch(Exception ex){launch.IsChecked=launch.IsChecked!=true;Warn(ex.Message);}
            };
            toggle=Board.Bind("Power",delegate {
                try {
                    if(proxy.Owns()) proxy.Restore();
                    else if(engine!=null && engine.Running) proxy.Apply(cfg.Port);
                    proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);
                    Sync();
                } catch(Exception ex){Warn(ex.Message);}
            });
            Board.Bind("Report",OpenReport);
            Board.Bind("Health",OpenHealth);
            Board.Bind("Failover",OpenFailover);
            Board.Footer("正在启动独立核心…");
            tray=new Tray(this,Reveal);
            tray.Item("打开 "+Brand.Name,Reveal);
            themeMenu=tray.Item("",ChangeTheme);
            tray.Item("换线与熔断详情",delegate {Reveal();OpenFailover();});
            tray.Item("服务健康",delegate {Reveal();OpenHealth();});
            tray.Item("全部测速",TestLines);
            tray.Item("分流诊断",delegate {Reveal();OpenReport();});
            processMenu=tray.Item("进程代理",delegate {Reveal();OpenProcessDialog();});
            tray.Item("退出并还原",Quit).Margin=new Thickness(0,5,0,0);
            ApplyLook(Appearance.Read(home));
            SyncProcessRelay(true);
            IsVisibleChanged+=delegate {ResizeOrShow();};
            StateChanged+=delegate {ResizeOrShow();};
            timer.Tick+=delegate {
                SyncProcessRelay();
                if(waitingForPort) {
                    if(!applying && !exiting && Engine.PortAvailable(cfg.Port)) Apply(cfg);
                } else Poll(false);
            };
            SourceInitialized+=delegate {
                UpdatePollCadence();
                showRelay=showProcessProxy && !minimized;
                Apply(cfg);
            };
            Sync();
        }
        void OpenHealth() {
            if(ClosingNow || OwnedWindows.Count>0 || applying || startingRelay || engine==null || !engine.Running)return;
            var page=new HealthDialog(engine.Smart.Book,cfg,Amber);
            if(ShowPanel(page) && (!cfg.ServiceModes.SequenceEqual(page.Result.ServiceModes) ||
                cfg.ServiceDiagnostics!=page.Result.ServiceDiagnostics))Apply(page.Result);
        }
        void OpenFailover() {
            if(ClosingNow || OwnedWindows.Count>0 || applying || engine==null || !engine.Running)return;
            ShowPanel(new FailoverDialog(engine,Amber));
            if(!ClosingNow && !applying && !polling)Poll(false);
        }
        void OpenReport() {
            if(ClosingNow || OwnedWindows.Count>0 || applying || engine==null || !engine.Running)return;
            ShowPanel(new RouteDialog(engine,cfg,Amber));
        }
        void OpenProcessDialog() {
            if(ClosingNow || OwnedWindows.Count>0 || processDialogOpen || applying || startingRelay)return;
            processDialogOpen=true;
            try {
                var current=engine;
                var settings=cfg;
                ShowPanel(new ProcessDialog(processRelay,cfg.Port,Amber,delegate {
                    if(current==null || !current.Running)throw new InvalidOperationException("请等待统一入口就绪后重试。");
                    return current.PrepareSky(settings);
                }));
                relayIssue=null;
            } finally {
                processDialogOpen=false;
                if(!ClosingNow) {
                    SyncProcessRelay(true);
                    if(!processRelay.Running)ReleaseSky();
                }
            }
        }
        void ReleaseSky() {
            var current=engine;
            var settings=cfg;
            if(current==null || !current.SkyEnabled || !current.Running)return;
            Task.Run(()=>current.ReleaseSky(settings)).ContinueWith(t=>{
                if(t.IsFaulted && !ClosingNow)Board.Write("RelayDetail","关闭专用入口失败，请检查核心状态。");
            },ui);
        }
        async void StartupRelay() {
            if(ClosingNow || startingRelay || processDialogOpen || !processRelay.TakeStartup())return;
            startingRelay=true;
            var current=engine;
            var settings=cfg;
            try {
                Sync();
                Board.Write("RelayDetail","正在检查统一入口，等待 Windows 授权…");
                ProcessRelay.ValidatePath(processRelay.Name,processRelay.Port,settings.Port,true,true);
                if(!ProcessRelay.Available)throw new InvalidOperationException("缺少进程代理组件。");
                await Task.Run(delegate {
                    int pid=current.PrepareSky(settings);
                    processRelay.Start("Skydive.exe",settings.Port,settings.Port,pid,true);
                });
                relayIssue=null;
            } catch(Exception ex) {
                relayIssue=ex.Message;
                if(!ClosingNow) {
                    ReleaseSky();
                    if(!IsVisible || WindowState==WindowState.Minimized)
                        tray.Warning("Skydive 转发未启动",relayIssue);
                }
            } finally {
                startingRelay=false;
                if(!ClosingNow) {SyncProcessRelay(true);Sync();ShowRelayIfRequested();}
                else if(exiting && !IsClosed && !InFlight)Close();
            }
        }
        void ShowRelayIfRequested() {
            if(!showRelay || startingRelay || applying || ClosingNow)return;
            showRelay=false;
            Dispatcher.BeginInvoke(new Action(OpenProcessDialog));
        }
        void SyncProcessRelay(bool force=false) {
            bool active=processRelay.Running;
            if(active)Board.Write("RelayDetail",processRelay.Status+(processRelay.AutoStart?"  ·  随应用启动":""));
            if(!force && active==processActive)return;
            if(processActive && !active && !processDialogOpen && !force) {
                relayIssue="转发已停止，请检查入口或重新启动转发。";
                ReleaseSky();
            }
            processActive=active;
            string name=processRelay.Name;
            if(name.Length>28)name=name.Substring(0,22)+"…"+name.Substring(name.Length-4);
            string destination=processRelay.ViaHub?"统一入口 "+processRelay.Port:"127.0.0.1:"+processRelay.Port;
            Board.Write("RelayRoute",(active?"":"未开启   ·   ")+name+"   →   "+destination);
            Board.ColorText("RelayRoute",active?"Good":"Muted");
            if(!active)Board.Write("RelayDetail",relayIssue??(!ProcessRelay.Available?"当前版本未安装进程代理组件":
                processRelay.AutoStart?"已设置随 ProxyHub 启动转发":"开启后仅转发该程序的新连接，无需 TUN"));
            Board.ColorText("RelayDetail",!active && relayIssue!=null?"Warning":"Muted");
            processButton.Content=active?"管理转发":"进程代理";
            Dashboard.Describe(processButton,active?"管理 "+processRelay.Name+" 的转发":"进程代理，单独转发指定程序");
            processMenu.Header=active?"进程代理 · "+processRelay.Name+" → "+processRelay.Port:"进程代理";
        }
        void StopTraffic() {
            trafficGeneration++;
            if(trafficWatch!=null)trafficWatch.Dispose();
            trafficWatch=null;
            lastPush=0;
        }
        void SyncTraffic() {
            if(ClosingNow || !IsVisible || WindowState==WindowState.Minimized || engine==null || !engine.Running) {
                StopTraffic();
                return;
            }
            if(trafficWatch!=null || applying)return;
            int generation=++trafficGeneration;
            trafficWatch=engine.WatchTraffic((up,down)=>{
                Dispatcher.BeginInvoke(new Action(delegate {
                    if(generation!=trafficGeneration || ClosingNow)return;
                    lastPush=DateTime.UtcNow.Ticks;
                    Board.Rates(up,down,Bytes(up)+"/s",Bytes(down)+"/s");
                }));
            });
        }
        void ResizeOrShow() {
            if(ClosingNow)return;
            SyncTraffic();
            UpdatePollCadence();
            if(!IsVisible || WindowState==WindowState.Minimized)lastRateTicks=0;
            if(IsVisible && WindowState!=WindowState.Minimized && engine!=null && engine.Running && !applying && !polling &&
                (lastRateTicks==0 || DateTime.UtcNow.Ticks-lastRateTicks>TimeSpan.TicksPerMillisecond*ActivePollMs))
                Poll(false);
        }

        void UpdatePollCadence() {
            int next=(!IsVisible || WindowState==WindowState.Minimized)?IdlePollMs:ActivePollMs;
            if(timer.Interval.TotalMilliseconds!=next)timer.Interval=TimeSpan.FromMilliseconds(next);
        }
        static string StartupCommand {get{return "\""+typeof(Program).Assembly.Location+"\" --tray";}}
        void Reveal() {
            if(ClosingNow)return;
            Show();WindowState=WindowState.Normal;
            if(OwnedWindows.Count>0)OwnedWindows[0].Activate();else Activate();
        }
        protected override void RefreshThemeActions() {
            Board.Palette(Amber);
            themeMenu.Header=theme.ToolTip.ToString();
            tray.Theme(this,TrayIcon.Handle);
        }
        void ChangeTheme() {
            bool next=!Amber;
            ApplyLook(next);
            try {Settings.Save(Path.Combine(home,"appearance.json"),new Appearance {Amber=next});}
            catch(Exception){Warn("暂时无法保存主题偏好，本次切换仍然有效。");}
        }
        internal void Quit() {
            if(OwnedWindows.Count>0) {
                OwnedWindows[0].Close();
                if(OwnedWindows.Count>0)return;
            }
            exiting=true;Close();
        }
        bool ClosingNow {get{return exiting || IsClosed;}}
        void TestLines(){if(engine!=null && engine.Running) Poll(true);else Apply(cfg);}
        void Change(int mode,int pref) {
            if(!applying && !waitingForPort && cfg.Mode==mode && cfg.Preferred==pref && engine!=null && engine.Running)return;
            var next=cfg.Copy();next.Mode=mode;next.Preferred=pref;
            Apply(next);
        }
        static readonly string[] ModeHints={
            "域名和进程按规则分配，其余连接走低延迟线路。","延迟相近时保留当前线路，减少频繁切换。",
            "首选线路失效后自动切换，恢复可用后优先切回。","按目标散列分配连接，同一站点尽量使用相同出口。",
            "只使用锁定线路，失效时不自动切换。"};
        void Sync(bool statusOnly=false, Settings preview=null) {
            if(ClosingNow)return;
            processButton.IsEnabled=processMenu.IsEnabled=!applying && !startingRelay;
            var view=preview??cfg;
            bool ready=engine!=null && engine.Running;
            Board.Write("PowerText",proxyOwned?"还原系统代理":"接管系统代理");
            toggle.IsEnabled=!applying && (proxyOwned || ready);
            Board.Status(waitingForPort?"等待释放端口 "+view.Port:applying?"正在更新…":ready?"正在运行":"未启动",
                waitingForPort?"Warning":ready?"Good":"Muted",proxyDesc);
            test.IsEnabled=!applying && !jobs.Testing;
            check.IsEnabled=ready && !applying && !jobs.Checking;
            check.Content=jobs.Checking?"测试中…":"测试入口";
            Board.Write("SpeedText",jobs.Testing?"测速中…":waitingForPort?"立即重试":ready?"上游测速":"重新启动");
            if(statusOnly && ready && !waitingForPort)return;
            priority.IsChecked=view.DirectFirst;
            priority.IsEnabled=!applying && view.Mode==0;
            clear.IsEnabled=!applying && ready && (view.UseSmart || tripped>0 || HasServices(view));
            Board.ActionPart("Health").IsEnabled=ready && !applying && !startingRelay;
            Board.ActionPart("Failover").IsEnabled=ready && !applying;
            if(!view.UseSmart)Board.Write("Savings",view.Mode==0?"直连优先已关闭":"切换到智能分流后可启用直连优先。");
            options.IsEnabled=!applying && !startingRelay;
            Board.Write("Endpoint","127.0.0.1:"+view.Port);
            Board.Write("Hint",waitingForPort?"可在设置中调整入口端口。":
                view.UseSmart?"先按规则分流，其他连接直连失败后转入代理。":ModeHints[view.Mode]);
            if(waitingForPort) {
                Board.Write("Diagnostic","入口尚未启动，无法转发流量。");
                Board.Reset();
                for(int i=0;i<3;i++)Board.Lane(i,"未测速",0,"Muted","—",false);
            }
            for(int i=0;i<5;i++) {
                Board.Modes[i].Tag=view.Mode==i?"active":null;
                Board.Modes[i].IsEnabled=!applying && !startingRelay;
            }
            Board.Write("PreferredName",Settings.Labels[view.Preferred]);
            Board.Write("PreferredLabel",view.Mode==4?"锁定线路":"首选线路");
            Board.Part<System.Windows.FrameworkElement>("PreferredBox").Visibility=
                view.Mode==2 || view.Mode==4?System.Windows.Visibility.Visible:System.Windows.Visibility.Collapsed;
            Board.ActionPart("Preferred").IsEnabled=!applying && !startingRelay;
            for(int i=0;i<3;i++) {
                Board.Protocol[i].Text=view.Protocols[i].ToUpperInvariant()+"   ·   "+view.Ports[i];
                Board.Locks[i].IsEnabled=!applying && !startingRelay;
                Board.Locks[i].Tag=view.Mode==4 && view.Preferred==i?"active":null;
            }
        }
        static bool HasServices(Settings settings) {return Enumerable.Range(0,Services.Names.Length).Any(settings.Managed);}
        void Apply(Settings next) {
            if(exiting)return;
            if(startingRelay)return;
            if(processRelay.Running && ((processRelay.ViaHub?next.Port!=processRelay.Port:next.Port==processRelay.Port) ||
                next.Port==34010 || next.Port==34011 || next.Ports.Any(p=>p==34010 || p==34011))) {
                Warn("该端口正用于进程代理，请选择其他入口端口。");
                return;
            }
            if(!jobs.Begin(Work.Apply)){jobs.Pending=next;return;}
            stateEpoch++;
            bool samePort=engine!=null && engine.Running && next.Port==cfg.Port;
            if(!samePort)StopTraffic();
            Sync(false,samePort?next:cfg);
            Board.Footer("正在应用配置…");
            bool ownedNow=proxyOwned;
            string descNow=proxyDesc;
            bool restarted=false;
            Task.Run(delegate {
                if(next.Port!=cfg.Port && proxy.Owns())throw new Exception("请先还原系统代理，再更换入口端口。");
                if(engine==null || !engine.Running || next.Port!=cfg.Port) {
                    var fresh=new Engine {ServiceDirectory=home};
                    try {fresh.Start(Path.Combine(home,"core-"+next.Port),next);}
                    catch {fresh.Dispose();throw;}
                    if(engine!=null)engine.Dispose();
                    engine=fresh;
                    restarted=true;
                } else engine.Reload(next);
                proxy.Inspect(next.Port,out ownedNow,out descNow);
            }).ContinueWith(work=>Applied(work,next,ownedNow,descNow,restarted),ui);
        }
        void Applied(Task work,Settings next,bool ownedNow,string descNow,bool restarted) {
            bool ok=false;
            try {
                work.GetAwaiter().GetResult();
                cfg=next;listeners=null;failures=0;ok=true;waitingForPort=false;
                proxyOwned=ownedNow;proxyDesc=descNow;
                if(restarted) {
                    lastRateTicks=0;upRate=0;downRate=0;
                    Board.Reset();
                }
                Board.ColorText("Diagnostic","Muted");
                Board.Write("Diagnostic",cfg.StartupNote??("可通过端口 "+cfg.Port+" 验证转发，不会更改系统代理。"));
                cfg.StartupNote=null;
                Settings.Save(config,cfg);
            } catch(PortBusyException ex) {
                if(engine!=null && engine.Running) {
                    Board.Footer("新端口 "+next.Port+" 不可用。当前入口仍为 "+cfg.Port+"，请释放新端口后重新应用。");
                } else {
                    cfg=next;waitingForPort=true;Board.Footer(ex.Message);
                    try {Settings.Save(config,cfg);} catch(Exception err){Warn(err.Message);}
                    timer.Start();
                }
            } catch(Exception ex) {
                Board.Footer(ex.Message);
                if(!ClosingNow && engine!=null && engine.Running)
                    Board.Write("Diagnostic",ex.Message);
                else {Reveal();Warn(ex.Message);}
            }
            finally {FinishWork(false);SyncTraffic();}
            if(ok && !ClosingNow) {
                timer.Start();
                if(!applying && !polling) {
                    StartupRelay();
                    ShowRelayIfRequested();
                    if(!startingRelay)Poll(false);
                }
            }
        }
        static string Bytes(long n) {
            if(n<1024) return n+" B";
            if(n>=1073741824) return (n/1073741824.0).ToString("0.00")+" GB";
            if(n>=1048576) return (n/1048576.0).ToString("0.0")+" MB";
            return (n/1024.0).ToString("0.0")+" KB";
        }
        void Poll(bool manual,bool throughEntry=false) {
            if(exiting)return;
            if(!jobs.Begin(manual?Work.Speed:throughEntry?Work.Entry:Work.Refresh)) {
                if(manual || throughEntry)Sync();
                return;
            }
            if(engine==null || !engine.Running) {
                jobs.Reset();
                timer.Stop();
                try {proxy.Restore();proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);}catch(Exception ex){Warn(ex.Message);}
                Sync();Board.Footer("核心已停止，请检查端口后重新启动。");Reveal();return;
            }
            int epoch=stateEpoch;
            if(manual){Sync();Board.Footer("正在通过三个上游测速…");}
            if(throughEntry){Sync();Board.ColorText("Diagnostic","Muted");Board.Write("Diagnostic","正在通过 127.0.0.1:"+cfg.Port+" 测试实际转发…");}
            int result=0;
            string problem=null;
            bool ownedNow=proxyOwned;
            string descNow=proxyDesc;
            bool[] nowListeners=null;
            bool includeTraffic=manual || throughEntry || (IsVisible && WindowState!=WindowState.Minimized);
            var snapshot=cfg;
            var current=engine;
            var previous=listeners;
            Task.Run(delegate {
                nowListeners=Peer.Listening(snapshot.Ports);
                if(manual || (previous!=null && !nowListeners.SequenceEqual(previous))) current.Test(snapshot);
                if(throughEntry) {
                    try {result=current.CheckEntry(snapshot);}
                    catch(WebException ex){problem=ex.Status.ToString();}
                    catch(Exception){problem="无法完成请求";}
                }
                proxy.Inspect(snapshot.Port,out ownedNow,out descNow);
                return current.Read(includeTraffic);
            }).ContinueWith(work=>FinishPoll(work,epoch,manual,throughEntry,result,problem,ownedNow,descNow,nowListeners),ui);
        }
        void FinishPoll(Task<State> work,int epoch,bool manual,bool throughEntry,int result,string problem,bool ownedNow,string descNow,bool[] nowListeners) {
            try {
                var state=work.GetAwaiter().GetResult();
                if(ClosingNow)return;
                if(epoch==stateEpoch) {
                    if(nowListeners!=null) listeners=nowListeners;
                    proxyOwned=ownedNow;proxyDesc=descNow;
                    failures=0;
                    if(!state.HasTraffic) {
                        if(IsVisible && WindowState!=WindowState.Minimized)
                            Dispatcher.BeginInvoke(new Action(delegate {if(!ClosingNow && !polling && !applying)Poll(false);}));
                        return;
                    }
                    if(throughEntry) {
                        bool success=result>=200 && result<300;
                        Board.ColorText("Diagnostic",success?"Good":"Danger");
                        Board.Write("Diagnostic",DateTime.Now.ToString("HH:mm:ss")+"    入口 "+cfg.Port+
                            (success?" 测试通过，":" 测试未通过，")+(problem??("HTTP "+result))+
                            (success?"，已验证转发。":"。请核对线路、协议和测速地址。"));
                    }
                    int count=0;
                    string primary=cfg.Mode==4?Settings.Names[cfg.Preferred]:
                        cfg.Mode==2?state.Preferred[cfg.Preferred]:state.Fast;
                    for(int i=0;i<3;i++) {
                        int d=state.Delay[i];
                        bool hasListener=listeners!=null && listeners[i];
                        bool good=hasListener && d>0;
                        if(good) count++;
                        string latText=!hasListener?"未监听":d<0?"等待测速":d==0?"测速失败":d+" ms";
                        string tone=good?(d<150?"Good":d<400?"Warning":"Danger"):d==0 && hasListener?"Danger":"Muted";
                        string roleText=cfg.Mode==3?(good?"参与均衡":"—"):
                            Settings.Names[i]==primary?(cfg.Mode==4?"已锁定":cfg.UseSmart?"回退首选":cfg.Mode==0?"默认出口":"已选中"):
                            cfg.Mode==4?"—":!good?"—":cfg.Mode==0?"按规则":"备用";
                        bool isPrimaryRole=roleText=="已锁定" || roleText=="回退首选" || roleText=="默认出口" || roleText=="已选中";
                        Board.Lane(i,latText,!good?0:d<150?3:d<400?2:1,tone,roleText,isPrimaryRole);
                    }
                    long nowTicks=DateTime.UtcNow.Ticks;
                    bool baseline=lastRateTicks<=0;
                    if(!baseline) {
                        double dt=(nowTicks-lastRateTicks)/10000000.0;
                        if(dt>0.25 && state.Up>=lastUpBytes && state.Down>=lastDownBytes) {
                            upRate=(long)((state.Up-lastUpBytes)/dt);
                            downRate=(long)((state.Down-lastDownBytes)/dt);
                        } else { upRate=0; downRate=0; }
                    }
                    lastUpBytes=state.Up; lastDownBytes=state.Down; lastRateTicks=nowTicks;
                    bool live=lastPush>0 && nowTicks-lastPush<TimeSpan.TicksPerSecond*4;
                    if(baseline && !live) {
                        Board.Reset();
                        upRate=downRate=0;
                    }
                    Board.Sample(count,state.Connections,baseline?-1:upRate,baseline?-1:downRate,
                        live?null:baseline?"—":Bytes(upRate)+"/s",live?null:baseline?"—":Bytes(downRate)+"/s",
                        "累计 "+Bytes(state.Up),"累计 "+Bytes(state.Down));
                    tripped=state.TrippedCount;
                    clear.IsEnabled=!applying && (cfg.UseSmart || tripped>0 || HasServices(cfg));
                    Board.ActionPart("Failover").Content="换线 "+state.FailoverCount+" · 熔断 "+tripped;
                    if(cfg.UseSmart)Board.Write("Savings","直连 "+state.DirectCount+" 次   ·   回退 "+state.FallbackCount+" 次   ·   缓存 "+state.Cached+" 项   ·   "+Bytes(state.DirectBytes));
                    Board.Footer(cfg.Mode==4 && (listeners==null || !listeners[cfg.Preferred] || state.Delay[cfg.Preferred]==0)?
                        "已锁定 "+Settings.Labels[cfg.Preferred]+"（"+cfg.Ports[cfg.Preferred]+"），当前不可用，手动锁定不会自动切换。":
                        count==0?(cfg.UseSmart?"尚无可用代理，仍可直连。请检查客户端、上游端口和测速地址。":"尚无测速成功的线路。请检查客户端、上游端口和测速地址。"):
                        state.ServiceNote!=null?state.ServiceNote:
                        state.Up==0 && state.Down==0?"尚未统计到入口流量。可将单个应用的代理设为 127.0.0.1:"+cfg.Port+"，或点击「测试入口」。":
                        "每 "+cfg.Interval+" 秒测速    ·    "+new Uri(cfg.TestUrl).Host+"    ·    统计统一入口及托管流量，不含独立转发");
                }
            } catch(Exception ex) {
                if(ClosingNow || epoch!=stateEpoch)return;
                Board.Footer("读取核心状态失败。"+ex.Message);
                if(++failures>=3) {
                    timer.Stop();
                    StopTraffic();
                    try {proxy.Restore();engine.Dispose();proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);}catch(Exception err){Warn(err.Message);}
                    Reveal();
                }
            } finally {FinishWork(!manual && !throughEntry);}
        }
        void FinishWork(bool statusOnly) {
            jobs.Current=Work.Idle;
            if(IsClosed)return;
            if(exiting){if(!InFlight)Close();return;}
            if(jobs.Pending!=null) {
                var next=jobs.Pending;jobs.Pending=null;
                Apply(next);
                if(applying)return;
            }
            Sync(statusOnly);
            var work=jobs.Take();
            if(work!=Work.Idle)Poll(work==Work.Speed,work==Work.Entry);
        }
        bool endingSession;
        internal void EndSession() {endingSession=exiting=true;Close();}
        protected override void OnClosing(CancelEventArgs e) {
            base.OnClosing(e);
            if(!exiting){e.Cancel=true;Hide();return;}
            if(InFlight && !endingSession){e.Cancel=true;return;}
            try {proxy.Restore();}
            catch(Exception ex) {
                if(!endingSession) {
                    exiting=false;e.Cancel=true;
                    // Discard queued tests, but apply any settings saved before the exit attempt.
                    jobs.Reset();
                    FinishWork(false);
                    Warn(ex.Message);
                    return;
                }
            }
            timer.Stop();
            StopTraffic();
            processRelay.Dispose();
            if(engine!=null)engine.Dispose();
        }
    }
}
