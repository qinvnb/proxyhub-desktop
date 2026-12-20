using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using WButton=System.Windows.Controls.Button;
using Timer = System.Windows.Forms.Timer;

namespace ProxyHub {
    static class Program {
        internal static string DataDirectory() {
#if PROXYHUB_PORTABLE
            return Path.Combine(Application.StartupPath,"data");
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
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var one = new Mutex(true,@"Local\proxy-hub-desktop",out first)) {
                if (!first) { MessageBox.Show(Brand.Name+" 已在运行，请从通知区域打开。",Brand.Name);return; }
                string home=DataDirectory();
                try {
                    Directory.CreateDirectory(home);
                    using(var desk=new Desk(home,args.Contains("--tray"),null,args.Contains("--process-proxy"))) Application.Run(desk);
                } catch(Exception ex) { Environment.ExitCode=1;MessageBox.Show(ex.Message,Brand.Name); }
            }
        }
    }

    sealed class Desk : Surface {
        const int ActivePollMs=2000, IdlePollMs=10000;
        readonly string home,config;
        readonly SystemProxy proxy;
        readonly ProcessRelay processRelay;
        internal readonly Dashboard Board;
        readonly WButton processButton;
        readonly ToolStripMenuItem processMenu;
        bool processDialogOpen,processActive;
        bool startingRelay,showRelay;
        string relayIssue;
        readonly TaskScheduler ui;
        readonly Timer timer=new Timer { Interval=ActivePollMs };
        readonly NotifyIcon tray;
        readonly WButton theme;
        readonly ToolStripMenuItem themeMenu;
        readonly TrayRenderer trayMenu=new TrayRenderer();
        readonly WButton test,toggle,options,check,clear;
        readonly System.Windows.Controls.CheckBox priority;

        static readonly string[] apps={@"Phantom\phantom.exe",@"Clash Verge\clash-verge.exe",@"v2rayN\v2rayN.exe"};
        static void OpenClient(int index) {
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),apps[index]);
            string file=Path.Combine(Application.StartupPath,"clients.local.json");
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
        bool applying,polling,testing,checking,exiting;
        bool waitingForPort;
        Settings pending;
        bool pendingTest,pendingCheck;
        bool[] listeners;
        int failures,stateEpoch;
        bool proxyOwned;
        string proxyDesc="系统代理未启用";
        long lastUpBytes,lastDownBytes,lastRateTicks,upRate,downRate;
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        bool InFlight {get{return applying||polling||testing||checking||startingRelay;}}

        public Desk(string folder,bool minimized,string testKey=null,bool showProcessProxy=false) : base(Brand.Name,Dashboard.DesignWidth,Dashboard.DesignHeight) {
            ui=TaskScheduler.FromCurrentSynchronizationContext();
            home=folder;config=Path.Combine(home,"settings.json");proxy=new SystemProxy(home,testKey);
            processRelay=new ProcessRelay(home);
            string startupKey=testKey??RunKey;
            proxy.Restore();
            proxy.Inspect(Settings.DefaultPort,out proxyOwned,out proxyDesc);
            cfg=Settings.Load(config);
            proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);

            Board=new Dashboard();
            Controls.Add(Board);
            Board.Drag=delegate {MoveFromHeader(false);};
            Board.SystemMenu=delegate {MoveFromHeader(true);};
            Board.Bind("Close",Close);
            Board.Bind("Minimize",delegate {WindowState=FormWindowState.Minimized;});
            Board.Bind("Copy",delegate {
                string address=Board.TextPart("Endpoint").Text;
                try {Clipboard.SetText(address);Board.Write("Diagnostic","已复制本机入口 "+address);}
                catch(Exception ex){Warn(ex.Message);}
            });
            theme=Board.Bind("Theme",ChangeTheme);
            options=Board.Bind("Settings",delegate {
                using(var o=new Options(cfg,Amber)) if(ShowPanel(o)==DialogResult.OK)Apply(o.Result);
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
                Board.Write("Diagnostic","已清除直连判断缓存。新连接将重新检测。");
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
            Board.Footer("正在启动独立核心…");
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开 "+Brand.Name,null,delegate {Reveal();});
            themeMenu=new ToolStripMenuItem("",null,delegate {ChangeTheme();});
            menu.Items.Add(themeMenu);
            menu.Items.Add("全部测速",null,delegate {TestLines();});
            menu.Items.Add("分流诊断",null,delegate {Reveal();OpenReport();});
            processMenu=new ToolStripMenuItem("进程代理",null,delegate {Reveal();OpenProcessDialog();});
            menu.Items.Add(processMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并还原",null,delegate {Quit();});
            tray=new NotifyIcon {Text=Brand.Name,ContextMenuStrip=menu};
            ApplyLook(Appearance.Read(home));
            tray.Visible=true;
            tray.DoubleClick+=delegate {Reveal();};
            SyncProcessRelay(true);
            VisibleChanged+=ResizeOrShow;
            Resize+=ResizeOrShow;
            timer.Tick+=delegate {
                SyncProcessRelay();
                if(waitingForPort) {
                    if(!applying && !exiting && Engine.PortAvailable(cfg.Port)) Apply(cfg);
                } else Poll(false);
            };
            Shown+=delegate {
                if(minimized)Hide();
                UpdatePollCadence();
                showRelay=showProcessProxy && !minimized;
                Apply(cfg);
            };
            Sync();
        }
        void OpenReport() {
            if(ClosingNow || applying || engine==null || !engine.Running)return;
            using(var dialog=new RouteDialog(engine,cfg,Amber))ShowPanel(dialog);
        }
        void OpenProcessDialog() {
            if(ClosingNow || processDialogOpen || applying || startingRelay)return;
            processDialogOpen=true;
            try {
                var current=engine;
                var settings=cfg;
                using(var dialog=new ProcessDialog(processRelay,cfg.Port,Amber,delegate {
                    if(current==null || !current.Running)throw new InvalidOperationException("请等待统一入口就绪后重试。");
                    return current.PrepareSky(settings);
                }))ShowPanel(dialog);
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
                    if(!Visible || WindowState==FormWindowState.Minimized)
                        tray.ShowBalloonTip(5000,"Skydive 转发未启动",relayIssue,ToolTipIcon.Warning);
                }
            } finally {
                startingRelay=false;
                if(!ClosingNow) {SyncProcessRelay(true);Sync();ShowRelayIfRequested();}
                else if(exiting && !IsDisposed && !InFlight)Close();
            }
        }
        void ShowRelayIfRequested() {
            if(!showRelay || startingRelay || applying || ClosingNow)return;
            showRelay=false;
            BeginInvoke(new Action(OpenProcessDialog));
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
            processMenu.Text=active?"进程代理 · "+processRelay.Name+" → "+processRelay.Port:"进程代理";
        }
        void ResizeOrShow(object sender,EventArgs e) {
            UpdatePollCadence();
            if(!Visible || WindowState==FormWindowState.Minimized)lastRateTicks=0;
            if(Visible && WindowState!=FormWindowState.Minimized && engine!=null && engine.Running && !applying && !polling &&
                (lastRateTicks==0 || DateTime.UtcNow.Ticks-lastRateTicks>TimeSpan.TicksPerMillisecond*ActivePollMs))
                Poll(false);
        }

        void UpdatePollCadence() {
            int next=(!Visible || WindowState==FormWindowState.Minimized)?IdlePollMs:ActivePollMs;
            if(timer.Interval!=next) timer.Interval=next;
        }
        static string StartupCommand {get{return "\""+Application.ExecutablePath+"\" --tray";}}
        void Reveal(){Show();WindowState=FormWindowState.Normal;Activate();}
        protected override void RefreshThemeActions() {
            Board.Palette(Amber);
            themeMenu.Text=theme.ToolTip.ToString();
            tray.Icon=Icon;
            trayMenu.Amber=Amber;
            tray.ContextMenuStrip.Renderer=trayMenu;
            tray.ContextMenuStrip.Invalidate(true);
        }
        void ChangeTheme() {
            bool next=!Amber;
            ApplyLook(next);
            try {Settings.Save(Path.Combine(home,"appearance.json"),new Appearance {Amber=next});}
            catch(Exception){Warn("暂时无法保存主题偏好，本次切换仍然有效。");}
        }
        internal void Quit(){exiting=true;Close();}
        bool ClosingNow {get{return exiting || IsDisposed || Disposing;}}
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
            processButton.IsEnabled=processMenu.Enabled=!applying && !startingRelay;
            var view=preview??cfg;
            bool ready=engine!=null && engine.Running;
            Board.Write("PowerText",proxyOwned?"还原系统代理":"接管系统代理");
            toggle.IsEnabled=!applying && (proxyOwned || ready);
            Board.Status(waitingForPort?"等待释放端口 "+view.Port:applying?"正在更新…":ready?"正在运行":"未启动",
                waitingForPort?"Warning":ready?"Good":"Muted",proxyDesc);
            test.IsEnabled=!applying && !testing;
            check.IsEnabled=ready && !applying && !checking;
            check.Content=checking?"测试中…":"测试入口";
            Board.Write("SpeedText",testing?"测速中…":waitingForPort?"立即重试":ready?"上游测速":"重新启动");
            if(statusOnly && ready && !waitingForPort)return;
            priority.IsChecked=view.DirectFirst;
            priority.IsEnabled=!applying && view.Mode==0;
            clear.IsEnabled=!applying && ready && view.UseSmart;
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
        void Apply(Settings next) {
            if(exiting)return;
            if(startingRelay)return;
            if(processRelay.Running && ((processRelay.ViaHub?next.Port!=processRelay.Port:next.Port==processRelay.Port) ||
                next.Port==34010 || next.Port==34011 || next.Ports.Any(p=>p==34010 || p==34011))) {
                Warn("该端口正用于进程代理，请选择其他入口端口。");
                return;
            }
            if(applying || polling){pending=next;return;}
            applying=true;
            stateEpoch++;
            bool samePort=engine!=null && engine.Running && next.Port==cfg.Port;
            Sync(false,samePort?next:cfg);
            Board.Footer("正在应用配置…");
            bool ownedNow=proxyOwned;
            string descNow=proxyDesc;
            bool restarted=false;
            Task.Run(delegate {
                if(next.Port!=cfg.Port && proxy.Owns())throw new Exception("请先还原系统代理，再更换入口端口。");
                if(engine==null || !engine.Running || next.Port!=cfg.Port) {
                    var fresh=new Engine();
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
            } catch(Exception ex){Board.Footer(ex.Message);Reveal();Warn(ex.Message);}
            finally {FinishApply();}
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
            if(applying || polling) {
                if(manual) testing=true;
                if(throughEntry) checking=true;
                pendingTest|=manual;
                pendingCheck|=throughEntry;
                if(manual || throughEntry) Sync();
                return;
            }
            if(engine==null || !engine.Running) {
                timer.Stop();
                try {proxy.Restore();proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);}catch(Exception ex){Warn(ex.Message);}
                Sync();Board.Footer("核心已停止，请检查端口后重新启动。");Reveal();return;
            }
            polling=true;
            if(manual) testing=true;
            if(throughEntry) checking=true;
            int epoch=stateEpoch;
            if(manual){Sync();Board.Footer("正在通过三个上游测速…");}
            if(throughEntry){Sync();Board.ColorText("Diagnostic","Muted");Board.Write("Diagnostic","正在通过 127.0.0.1:"+cfg.Port+" 测试实际转发…");}
            int result=0;
            string problem=null;
            bool ownedNow=proxyOwned;
            string descNow=proxyDesc;
            bool[] nowListeners=null;
            bool includeTraffic=manual || throughEntry || (Visible && WindowState!=FormWindowState.Minimized);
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
                        if(Visible && WindowState!=FormWindowState.Minimized)
                            BeginInvoke(new Action(delegate {if(!ClosingNow && !polling && !applying)Poll(false);}));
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
                    if(baseline) {
                        Board.Reset();
                        upRate=downRate=0;
                    }
                    Board.Sample(count,state.Connections,baseline?-1:upRate,baseline?-1:downRate,
                        baseline?"—":Bytes(upRate)+"/s",baseline?"—":Bytes(downRate)+"/s",
                        "累计 "+Bytes(state.Up),"累计 "+Bytes(state.Down));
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
                    try {proxy.Restore();engine.Dispose();proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);}catch(Exception err){Warn(err.Message);}
                    Reveal();
                }
            } finally {FinishPollFlags(manual,throughEntry);}
        }
        void FinishApply() {
            applying=false;
            if(Disposing || IsDisposed)return;
            if(exiting && !InFlight){Close();return;}
            if(pending!=null) {
                var next=pending;pending=null;
                Apply(next);
                return;
            }
            Sync(false);
            if(pendingCheck && !polling) {pendingCheck=false;Poll(false,true);}
            else if(pendingTest && !polling) {pendingTest=false;Poll(true);}
        }
        void FinishPollFlags(bool manual,bool throughEntry) {
            polling=false;
            if(manual) testing=false;
            if(throughEntry) checking=false;
            if(Disposing || IsDisposed)return;
            if(exiting) {
                pendingTest=false; pendingCheck=false; testing=false; checking=false;
                if(!applying) Close();
                return;
            }
            if(pending!=null && !applying) {
                var next=pending;pending=null;
                Apply(next);
                return;
            }
            Sync(!manual && !throughEntry);
            if(pendingCheck) {pendingCheck=false;Poll(false,true);}
            else if(pendingTest) {pendingTest=false;Poll(true);}
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(!exiting && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}
            exiting=true;timer.Stop();
            if(InFlight && e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;return;}
            try {proxy.Restore();}
            catch(Exception ex) {if(e.CloseReason==CloseReason.UserClosing){exiting=false;e.Cancel=true;Warn(ex.Message);return;}}
            timer.Dispose();tray.Visible=false;tray.Dispose();
            processRelay.Dispose();
            if(engine!=null)engine.Dispose();
            base.OnFormClosing(e);
        }
    }
}
