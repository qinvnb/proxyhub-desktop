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
using Timer = System.Windows.Forms.Timer;

namespace ProxyHub {
    static class Program {
        [STAThread]
        public static void Main(string[] args) {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var one = new Mutex(true,@"Local\proxy-hub-desktop",out first)) {
                if (!first) { MessageBox.Show(Brand.Name+" 已在运行，请从通知区域打开。",Brand.Name);return; }
                string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProxyHub");
                try {
                    Directory.CreateDirectory(home);
                    using(var desk=new Desk(home,args.Contains("--tray"))) Application.Run(desk);
                } catch(Exception ex) { MessageBox.Show(ex.Message,Brand.Name); }
            }
        }
    }

    sealed class Desk : Surface {
        const int ActivePollMs=2000, IdlePollMs=10000;
        readonly string home,config;
        readonly SystemProxy proxy;
        readonly TaskScheduler ui;
        readonly Timer timer=new Timer { Interval=ActivePollMs };
        readonly NotifyIcon tray;
        readonly ActionButton theme;
        readonly ToolStripMenuItem themeMenu;
        readonly TrayRenderer trayMenu=new TrayRenderer();
        readonly Label status,route,endpoint,footer,preference,savings,diagnostic;
        readonly Label[] statTitles=new Label[4], stats=new Label[4];
        readonly Label[] line=new Label[3];
        readonly Label[] latency=new Label[3], role=new Label[3];
        readonly ActionButton test,toggle,options,check,clear;
        readonly CheckBox priority;
        readonly ActionButton[] locks=new ActionButton[3], modes=new ActionButton[5];
        readonly ComboBox preferred;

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
        bool InFlight {get{return applying||polling||testing||checking;}}

        public Desk(string folder,bool minimized,string testKey=null) : base(Brand.Name,960,676) {
            ui=TaskScheduler.FromCurrentSynchronizationContext();
            home=folder;config=Path.Combine(home,"settings.json");proxy=new SystemProxy(home,testKey);
            string startupKey=testKey??RunKey;
            proxy.Restore();
            proxy.Inspect(Settings.DefaultPort,out proxyOwned,out proxyDesc);
            cfg=Settings.Load(config);
            proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);

            Add(new Wordmark {Font=new Font("Segoe UI",17.5f,FontStyle.Bold)},24,10,344,40);
            status=L("正在准备",24,52,350,24,Sea,9.5f);
            Divider(383,19,1,50);
            endpoint=L("",406,18,182,28,Ink,12,true);
            L("HTTP  /  SOCKS5   ·   仅本机",406,47,182,20,Muted,9);
            B("复制入口",600,38,108,delegate {
                try {Clipboard.SetText(endpoint.Text);SetText(footer,"已复制本机入口 "+endpoint.Text+"。");}catch(Exception ex){Warn(ex.Message);}
            },false,Glyph.Copy,36);
            theme=B("",724,38,92,ChangeTheme,false,Glyph.Theme,36);
            options=B("设置",832,38,106,delegate {
                using(var o=new Options(cfg,Amber)) if(o.ShowDialog(this)==DialogResult.OK)Apply(o.Result);
            },true,Glyph.Gear,36);
            options.AccessibleName="设置，端口与规则";
            options.Font=new Font("Microsoft YaHei UI",10.5f,FontStyle.Bold);
            Sheet(0,0,960,88,Ink);
            InstallCaption(88);

            var captions=new[]{"可用线路","当前连接","累计上传","累计下载"};
            var iconFont=new Font(IconFontName,15);
            var icons=new[]{"\uE839","\uE968","\uE898","\uE896"};
            Sheet(22,104,916,76,Color.White);
            for(int i=0;i<stats.Length;i++) {
                int x=22+i*229;
                if(i>0)Divider(x,120,1,44);
                var icon=L(icons[i],x+20,119,30,46,Muted);
                icon.Font=iconFont;
                statTitles[i]=L(captions[i],x+58,114,160,21,Muted,9);
                stats[i]=L("—",x+58,135,160,35,Ink,15,true);
            }

            Sheet(22,196,206,362,Color.White);
            L("调度模式",39,207,168,30,Ink,11,true);
            var modeFont=new Font("Microsoft YaHei UI",10.5f);
            var symbols=new[]{Glyph.Route,Glyph.Fast,Glyph.Backup,Glyph.Balance,Glyph.Lock};
            for(int i=0;i<symbols.Length;i++) {
                int k=i;
                modes[i]=B(Settings.Modes[i],35,247+49*i,180,delegate {Change(k,cfg.Preferred);},false,symbols[i],40);
                modes[i].Font=modeFont;
                modes[i].Navigation=true;
            }
            Divider(40,497,170);
            preference=L("首选线路",38,510,61,30,Muted,9);
            preferred=Pick(Settings.Labels,cfg.Preferred,102,513,110);
            preferred.SelectionChangeCommitted+=delegate {Change(cfg.Mode,preferred.SelectedIndex);};

            Sheet(244,196,694,256,Color.White);
            L("上游线路",264,207,155,30,Ink,11,true);
            L("延迟",446,208,106,28,Muted,9);
            L("当前用途",576,208,116,28,Muted,9);
            test=B("上游测速",796,205,122,TestLines,false,Glyph.Speed,34);
            for(int i=0;i<3;i++) {
                int k=i,y=248+66*i;
                Divider(266,y,650);
                L(Settings.Labels[i],264,y+7,160,27,Ink,11,true);
                line[i]=L("",264,y+34,160,24,Muted,9);
                latency[i]=L("等待测速",446,y+17,118,32,Muted,9.5f,true);
                role[i]=L("",576,y+17,114,32,Muted);
                locks[i]=B("锁定",704,y+15,98,delegate {Change(4,k);},false,Glyph.Lock,36);
                B("打开",818,y+15,100,delegate {
                    try {OpenClient(k);} catch(Exception ex){Warn(ex.Message);}
                },false,Glyph.Launch,36);
            }

            Sheet(244,468,694,90,Color.White);
            priority=Add(new ThemeCheck {Text="直连优先",Font=new Font("Microsoft YaHei UI",10.5f,FontStyle.Bold)},266,479,124,32);
            priority.Click+=delegate {
                var next=cfg.Copy();next.DirectFirst=priority.Checked;Apply(next);
            };
            route=L("",403,478,515,33,Ink);
            savings=L("",264,514,511,32,Muted);
            clear=B("清除缓存",796,512,122,delegate {
                if(engine!=null)engine.ClearCache();
                SetText(diagnostic,"已清除直连判断缓存。新连接将重新检测。");
            },false,Glyph.Clear,36);

            check=B("测试入口",22,575,128,delegate {Poll(false,true);},false,Glyph.Pulse,42);
            diagnostic=L("",165,572,397,48,Muted,9);
            var launch=Add(new ThemeCheck {Text="登录时启动"},580,580,148,32);
            using(var k=Registry.CurrentUser.OpenSubKey(startupKey))
                launch.Checked=k!=null && (k.GetValue("ProxyHub") as string)==StartupCommand;
            launch.Click+=delegate {
                try {
                    using(var k=Registry.CurrentUser.CreateSubKey(startupKey)) {
                        if(launch.Checked)k.SetValue("ProxyHub",StartupCommand);
                        else k.DeleteValue("ProxyHub",false);
                    }
                } catch(Exception ex){launch.Checked=!launch.Checked;Warn(ex.Message);}
            };
            toggle=B("接管系统代理",750,575,188,delegate {
                try {
                    if(proxy.Owns()) proxy.Restore();
                    else if(engine!=null && engine.Running) proxy.Apply(cfg.Port);
                    proxy.Inspect(cfg.Port,out proxyOwned,out proxyDesc);
                    Sync();
                } catch(Exception ex){Warn(ex.Message);}
            },true,Glyph.Power,42);
            Divider(22,633,916);
            footer=L("正在启动独立核心…",21,638,918,30,Muted,9);
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开 "+Brand.Name,null,delegate {Reveal();});
            themeMenu=new ToolStripMenuItem("",null,delegate {ChangeTheme();});
            menu.Items.Add(themeMenu);
            menu.Items.Add("全部测速",null,delegate {TestLines();});
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并还原",null,delegate {Quit();});
            tray=new NotifyIcon {Text=Brand.Name,ContextMenuStrip=menu};
            DisplayTheme(Appearance.Read(home));
            tray.Visible=true;
            tray.DoubleClick+=delegate {Reveal();};
            VisibleChanged+=ResizeOrShow;
            Resize+=ResizeOrShow;
            timer.Tick+=delegate {
                if(waitingForPort) {
                    if(!applying && !exiting && Engine.PortAvailable(cfg.Port)) Apply(cfg);
                } else Poll(false);
            };
            Shown+=delegate { if(minimized) Hide(); UpdatePollCadence(); Apply(cfg); };
            Sync();
        }
        void ResizeOrShow(object sender,EventArgs e) {
            UpdatePollCadence();
            if(Visible && WindowState!=FormWindowState.Minimized && engine!=null && engine.Running && !applying && !polling &&
                (lastRateTicks==0 || DateTime.UtcNow.Ticks-lastRateTicks>TimeSpan.TicksPerMillisecond*ActivePollMs))
                Poll(false);
        }

        static void SetText(Control c, string value) {
            if(c.Text!=value) c.Text=value;
        }
        void UpdatePollCadence() {
            int next=(!Visible || WindowState==FormWindowState.Minimized)?IdlePollMs:ActivePollMs;
            if(timer.Interval!=next) timer.Interval=next;
        }
        static string StartupCommand {get{return "\""+Application.ExecutablePath+"\" --tray";}}
        void Reveal(){Show();WindowState=FormWindowState.Normal;Activate();}
        void DisplayTheme(bool amber) {
            theme.Text=amber?"浅色":"深色";
            theme.AccessibleName="切换到"+theme.Text+"主题";
            ApplyLook(amber);
            themeMenu.Text=theme.AccessibleName;
            tray.Icon=Icon;
            trayMenu.Amber=Amber;
            tray.ContextMenuStrip.Renderer=trayMenu;
        }
        void ChangeTheme() {
            bool next=!Amber;
            DisplayTheme(next);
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
            Settings view=preview??cfg;
            bool ready=engine!=null && engine.Running;
            SetText(toggle,proxyOwned?"还原系统代理":"接管系统代理");
            toggle.Enabled=!applying && (proxyOwned || ready);
            SetText(status,waitingForPort?"●  等待释放端口 "+view.Port:
                applying?"●  正在更新…":
                ready?"●  正在运行    ·    "+proxyDesc:"○  未启动");
            Tint(status,waitingForPort?WarnTone:ready?Sea:Muted);
            if(statusOnly && ready && !waitingForPort) {
                test.Enabled=!applying && !testing;
                check.Enabled=ready && !applying && !checking;
                return;
            }
            priority.Checked=view.DirectFirst;
            priority.Enabled=!applying && view.Mode==0;
            clear.Enabled=!applying && ready && view.UseSmart;
            if(!view.UseSmart)SetText(savings,view.Mode==0?"直连优先已关闭":"切换到智能分流后可启用直连优先。");
            check.Enabled=ready && !applying && !checking;
            SetText(test,waitingForPort?"立即重试":ready?"上游测速":"重新启动");
            test.Enabled=!applying && !testing;
            options.Enabled=!applying;
            SetText(endpoint,"127.0.0.1:"+view.Port);
            SetText(route,waitingForPort?"可先在「设置」中设置三个客户端的新端口。":
                view.UseSmart?"优先匹配规则，其他连接直连失败后再走代理。":ModeHints[view.Mode]);
            if(waitingForPort) {
                SetText(diagnostic,"入口尚未启动，无法转发流量。");
                SetText(statTitles[2],"累计上传");
                SetText(statTitles[3],"累计下载");
                for(int i=0;i<3;i++){
                    SetText(latency[i],"未测速"); Tint(latency[i],Muted);
                    SetText(role[i],"—"); Tint(role[i],Muted);
                }
            }
            for(int i=0;i<5;i++) {
                StyleButton(modes[i],view.Mode==i);
                modes[i].Enabled=!applying;
            }
            if(preferred.SelectedIndex!=view.Preferred) preferred.SelectedIndex=view.Preferred;
            preferred.Enabled=!applying && (view.Mode==2 || view.Mode==4);
            SetText(preference,view.Mode==4?"锁定线路":"首选线路");
            for(int i=0;i<3;i++) {
                SetText(line[i],view.Protocols[i].ToUpperInvariant()+"   ·   "+view.Ports[i]);
                locks[i].Enabled=!applying;
                StyleButton(locks[i],view.Mode==4 && view.Preferred==i);
            }
        }
        void Apply(Settings next) {
            if(exiting)return;
            if(applying){pending=next;return;}
            applying=true;
            stateEpoch++;
            bool samePort=engine!=null && engine.Running && next.Port==cfg.Port;
            Sync(false,samePort?next:cfg);
            SetText(footer,"正在应用配置…");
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
                if(restarted) {lastRateTicks=0;upRate=0;downRate=0;}
                Tint(diagnostic,Muted);
                SetText(diagnostic,"通过 "+cfg.Port+" 测试转发，不修改系统代理。");
                Settings.Save(config,cfg);
            } catch(PortBusyException ex) {
                if(engine!=null && engine.Running) {
                    SetText(footer,"新端口 "+next.Port+" 不可用。当前入口仍为 "+cfg.Port+"，请释放新端口后重新应用。");
                } else {
                    cfg=next;waitingForPort=true;SetText(footer,ex.Message);
                    try {Settings.Save(config,cfg);} catch(Exception err){Warn(err.Message);}
                    timer.Start();
                }
            } catch(Exception ex){SetText(footer,ex.Message);Reveal();Warn(ex.Message);}
            finally {FinishApply();}
            if(ok && !ClosingNow) {timer.Start();if(!applying && !polling)Poll(false);}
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
                Sync();SetText(footer,"核心已停止，请检查端口后重新启动。");Reveal();return;
            }
            polling=true;
            if(manual) testing=true;
            if(throughEntry) checking=true;
            int epoch=stateEpoch;
            if(manual){Sync();SetText(footer,"正在通过三个上游测速…");}
            if(throughEntry){Sync();Tint(diagnostic,Muted);SetText(diagnostic,"正在通过 127.0.0.1:"+cfg.Port+" 测试实际转发…");}
            int result=0;
            string problem=null;
            bool ownedNow=proxyOwned;
            string descNow=proxyDesc;
            bool[] nowListeners=null;
            Task.Run(delegate {
                nowListeners=Peer.Listening(cfg.Ports);
                if(manual || (listeners!=null && !nowListeners.SequenceEqual(listeners))) engine.Test(cfg);
                if(throughEntry) {
                    try {result=engine.CheckEntry(cfg);}
                    catch(WebException ex){problem=ex.Status.ToString();}
                    catch(Exception){problem="无法完成请求";}
                }
                proxy.Inspect(cfg.Port,out ownedNow,out descNow);
                return engine.Read();
            }).ContinueWith(work=>FinishPoll(work,epoch,manual,throughEntry,result,problem,ownedNow,descNow,nowListeners),ui);
        }
        void FinishPoll(Task<State> work,int epoch,bool manual,bool throughEntry,int result,string problem,bool ownedNow,string descNow,bool[] nowListeners) {
            try {
                var state=work.GetAwaiter().GetResult();
                if(ClosingNow)return;
                if(epoch==stateEpoch) {
                    if(nowListeners!=null) listeners=nowListeners;
                    proxyOwned=ownedNow;proxyDesc=descNow;
                    if(throughEntry) {
                        bool success=result>=200 && result<300;
                        Tint(diagnostic,success?Sea:Color.Firebrick);
                        SetText(diagnostic,DateTime.Now.ToString("HH:mm:ss")+"    入口 "+cfg.Port+
                            (success?" 测试通过，":" 测试未通过，")+(problem??("HTTP "+result))+
                            (success?"，已验证转发。":"。请核对线路、协议和测速地址。"));
                    }
                    failures=0;
                    int count=0;
                    string primary=cfg.Mode==4?Settings.Names[cfg.Preferred]:
                        cfg.Mode==2?state.Preferred[cfg.Preferred]:state.Fast;
                    for(int i=0;i<3;i++) {
                        int d=state.Delay[i];
                        bool hasListener=listeners!=null && listeners[i];
                        bool good=hasListener && d>0;
                        if(good) count++;
                        string latText=!hasListener?"未监听":d<0?"等待测速":d==0?"测速失败":d+" ms";
                        Color latColor=good?(d<150?Sea:d<400?WarnTone:Color.Firebrick):d==0 && hasListener?Color.Firebrick:Muted;
                        SetText(latency[i],good?"●  "+latText:latText);
                        Tint(latency[i],latColor);

                        string roleText=cfg.Mode==3?(good?"参与均衡":"—"):
                            Settings.Names[i]==primary?(cfg.Mode==4?"已锁定":cfg.UseSmart?"回退首选":cfg.Mode==0?"默认出口":"已选中"):
                            cfg.Mode==4?"—":!good?"—":cfg.Mode==0?"按规则":"备用";
                        bool isPrimaryRole=roleText=="已锁定" || roleText=="回退首选" || roleText=="默认出口" || roleText=="已选中";
                        SetText(role[i],roleText);
                        Tint(role[i],isPrimaryRole?AccentTone:Muted);
                    }
                    long nowTicks=DateTime.UtcNow.Ticks;
                    if(lastRateTicks>0) {
                        double dt=(nowTicks-lastRateTicks)/10000000.0;
                        if(dt>0.25 && state.Up>=lastUpBytes && state.Down>=lastDownBytes) {
                            upRate=(long)((state.Up-lastUpBytes)/dt);
                            downRate=(long)((state.Down-lastDownBytes)/dt);
                        } else { upRate=0; downRate=0; }
                    }
                    lastUpBytes=state.Up; lastDownBytes=state.Down; lastRateTicks=nowTicks;
                    SetText(statTitles[2],upRate>0?"上传 · "+Bytes(upRate)+"/s":"累计上传");
                    SetText(statTitles[3],downRate>0?"下载 · "+Bytes(downRate)+"/s":"累计下载");
                    SetText(stats[0],count+" / 3");
                    SetText(stats[1],state.Connections.ToString());
                    SetText(stats[2],Bytes(state.Up));
                    SetText(stats[3],Bytes(state.Down));
                    if(cfg.UseSmart)SetText(savings,"直连 "+state.DirectCount+" 次    ·    回退 "+state.FallbackCount+" 次    ·    缓存 "+state.Cached+" 项    ·    直连流量 "+Bytes(state.DirectBytes));
                    SetText(footer,cfg.Mode==4 && (listeners==null || !listeners[cfg.Preferred] || state.Delay[cfg.Preferred]==0)?
                        "已锁定 "+Settings.Labels[cfg.Preferred]+"（"+cfg.Ports[cfg.Preferred]+"），当前不可用，手动锁定不会自动切换。":
                        count==0?(cfg.UseSmart?"尚无可用代理，仍可直连。请检查客户端、上游端口和测速地址。":"尚无测速成功的线路。请检查客户端、上游端口和测速地址。"):
                        state.Up==0 && state.Down==0?"尚未统计到入口流量。可将单个应用的代理设为 127.0.0.1:"+cfg.Port+"，或点击「测试入口」。":
                        "每 "+cfg.Interval+" 秒测速    ·    "+cfg.TestUrl+"    ·    流量自本次启动起累计");
                }
            } catch(Exception ex) {
                if(ClosingNow)return;
                SetText(footer,"读取核心状态失败。"+ex.Message);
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
            if(engine!=null)engine.Dispose();
            base.OnFormClosing(e);
        }
    }
}
