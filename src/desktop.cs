using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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
        readonly string home,config;
        readonly SystemProxy proxy;
        readonly Timer timer=new Timer { Interval=3000 };
        readonly NotifyIcon tray;
        readonly ActionButton theme;
        readonly ToolStripMenuItem themeMenu;
        readonly TrayRenderer trayMenu=new TrayRenderer();
        readonly Label status,route,endpoint,stats,footer,preference;
        readonly Label[] line=new Label[3], latency=new Label[3], role=new Label[3];
        readonly ActionButton test,toggle,options,check,clear;
        readonly Label savings;
        readonly CheckBox priority;
        readonly Label diagnostic;
        readonly ActionButton[] locks=new ActionButton[3], modes=new ActionButton[5];
        readonly ComboBox preferred;
        readonly CheckBox launch;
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
        bool busy,exiting,updating;
        bool waitingForPort;
        Settings pending;
        bool pendingTest,pendingCheck;
        bool[] listeners;
        int failures;
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        public Desk(string folder,bool minimized,string testKey=null) : base(Brand.Name,960,676) {
            home=folder;config=Path.Combine(home,"settings.json");proxy=new SystemProxy(home,testKey);
            string startupKey=testKey??RunKey;
            proxy.Restore();
            cfg=Settings.Load(config);
            cfg.Config();
            Add(new Wordmark {Font=new Font("Segoe UI",21f,FontStyle.Bold)},26,10,350,45);
            status=L("正在准备",25,58,370,28,Sea,10);
            endpoint=L("",407,19,178,32,Ink,13,true);
            L("HTTP  /  SOCKS5   ·   仅本机",407,54,178,26,Muted,9);
            B("复制入口",604,40,110,delegate {
                try {Clipboard.SetText("127.0.0.1:"+cfg.Port);footer.Text="已复制本机入口。";}catch(Exception ex){Warn(ex.Message);}
            },false,Glyph.Copy,38);
            theme=B("",734,40,84,ChangeTheme,false,Glyph.Theme,38);
            options=B("设置",838,40,98,delegate {
                using(var o=new Options(cfg,Amber)) if(o.ShowDialog(this)==DialogResult.OK)Apply(o.Result);
            },true,Glyph.Gear,38);
            options.AccessibleName="设置，端口与规则";
            options.Font=new Font("Microsoft YaHei UI",10.5f,FontStyle.Bold);
            Sheet(0,0,960,96,Ink);
            InstallCaption(96);

            Sheet(24,116,220,408,Color.White);
            L("调度模式",42,130,176,30,Ink,12,true);
            var modeFont=new Font("Microsoft YaHei UI",10.5f);
            var symbols=new[]{Glyph.Route,Glyph.Fast,Glyph.Backup,Glyph.Balance,Glyph.Lock};
            for(int i=0;i<symbols.Length;i++) {
                int k=i;
                modes[i]=B(Settings.Modes[i],42,174+52*i,184,delegate {Change(k,cfg.Preferred);},false,symbols[i],40);
                modes[i].Font=modeFont;
            }
            Divider(42,439,184);
            preference=L("首选线路",40,446,186,25,Muted);
            preferred=Pick(Settings.Labels,cfg.Preferred,42,477,184);
            preferred.SelectedIndexChanged+=delegate {
                if (!updating && preferred.SelectedIndex>=0) Change(cfg.Mode,preferred.SelectedIndex);
            };
            Sheet(264,116,672,282,Color.White);
            L("上游线路",284,130,108,30,Ink,12,true);
            stats=L("",398,130,518,30,Muted);
            stats.TextAlign=ContentAlignment.MiddleRight;
            for(int i=0;i<3;i++) {
                int k=i,y=173+74*i;
                Divider(286,y,628);
                L(Settings.Labels[i],284,y+10,148,28,Ink,11,true);
                line[i]=L("",284,y+38,148,25,Muted,9);
                latency[i]=L("等待测速",452,y+20,114,32,Muted,10,true);
                role[i]=L("",584,y+20,96,32,Muted);
                locks[i]=B("锁定",706,y+18,96,delegate {Change(4,k);},false,Glyph.Lock,38);
                B("打开",818,y+18,96,delegate {
                    try {OpenClient(k);} catch(Exception ex){Warn(ex.Message);}
                },false,Glyph.Launch,38);
            }

            Sheet(264,414,672,110,Pale);
            priority=Add(new ThemeCheck {Text="直连优先",Font=new Font("Microsoft YaHei UI",10.5f,FontStyle.Bold)},286,431,126,32);
            priority.Click+=delegate {
                if(updating)return;
                var next=cfg.Copy();next.DirectFirst=priority.Checked;Apply(next);
            };
            route=L("",426,429,488,35,Ink);
            savings=L("",284,475,490,32,Muted);
            clear=B("清除缓存",794,473,120,delegate {
                if(engine!=null)engine.ClearCache();
                diagnostic.Text="已清除直连判断缓存。新连接将重新检测。";
            },false,Glyph.Clear,36);

            check=B("测试入口",24,546,132,delegate {Poll(false,true);},false,Glyph.Pulse,42);
            test=B("上游测速",174,546,132,delegate {if(engine!=null && engine.Running)Poll(true);else Apply(cfg);},false,Glyph.Speed,42);
            launch=Add(new ThemeCheck {Text="登录时启动"},573,551,150,32);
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
            toggle=B("接管系统代理",752,546,184,delegate {
                try {
                    if(proxy.Owns()) proxy.Restore();
                    else if(engine!=null && engine.Running) proxy.Apply(cfg.Port);
                    Sync();
                } catch(Exception ex){Warn(ex.Message);}
            },true,Glyph.Power,42);
            Divider(24,606,912);
            footer=L("正在启动独立核心…",23,613,914,24,Muted,9);
            diagnostic=L("",23,639,914,24,Muted,9);
            var menu=new ContextMenuStrip();
            menu.Items.Add("打开 "+Brand.Name,null,delegate {Reveal();});
            themeMenu=new ToolStripMenuItem("",null,delegate {ChangeTheme();});
            menu.Items.Add(themeMenu);
            menu.Items.Add("全部测速",null,delegate {if(engine!=null && engine.Running) Poll(true);else Apply(cfg);});
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出并还原",null,delegate {Quit();});
            tray=new NotifyIcon {Text=Brand.Name,ContextMenuStrip=menu};
            DisplayTheme(Appearance.Read(home));
            tray.Visible=true;
            tray.DoubleClick+=delegate {Reveal();};
            timer.Tick+=delegate {
                if(waitingForPort) {
                    if(!busy && !exiting && Engine.PortAvailable(cfg.Port)) Apply(cfg);
                } else Poll(false);
            };
            Shown+=delegate { if(minimized) Hide(); Apply(cfg); };
            Sync();
        }
        static string StartupCommand {get{return "\""+Application.ExecutablePath+"\" --tray";}}
        void Reveal(){Show();WindowState=FormWindowState.Normal;Activate();}
        void DisplayTheme(bool amber) {
            bool wasUpdating=updating;
            updating=true;
            try {ApplyLook(amber);} finally {updating=wasUpdating;}
            theme.Text=Amber?"浅色":"深色";
            theme.AccessibleName="切换到"+theme.Text+"主题";
            themeMenu.Text=theme.AccessibleName;
            tray.Icon=Icon;
            trayMenu.Amber=Amber;
            tray.ContextMenuStrip.Renderer=trayMenu;
        }
        void ChangeTheme() {
            bool next=!Amber;
            try {Settings.Save(Path.Combine(home,"appearance.json"),new Appearance {Amber=next});}
            catch(Exception){Warn("暂时无法保存主题偏好，本次切换仍然有效。");}
            DisplayTheme(next);
        }
        internal void Quit(){exiting=true;timer.Stop();Close();}
        bool ClosingNow {get{return exiting || IsDisposed || Disposing;}}
        void Change(int mode,int pref) {
            var next=cfg.Copy();next.Mode=mode;next.Preferred=pref;
            Apply(next);
        }
        void Sync() {
            if(ClosingNow)return;
            updating=true;
            bool ready=engine!=null && engine.Running;
            bool owned=proxy.Owns();
            priority.Checked=cfg.DirectFirst;
            priority.Enabled=!busy && cfg.Mode==0;
            clear.Enabled=!busy && ready && cfg.UseSmart;
            if(!cfg.UseSmart)savings.Text=cfg.Mode==0?"直连优先已关闭":"切换到智能分流后可启用直连优先。";
            toggle.Text=owned?"还原系统代理":"接管系统代理";
            toggle.Enabled=!busy && (owned || ready);
            check.Enabled=ready && !busy;
            test.Text=ready?"上游测速":"重新启动";
            options.Enabled=test.Enabled=!busy;
            endpoint.Text="127.0.0.1:"+cfg.Port;
            status.Text=ready?"●  正在运行    ·    "+proxy.Describe(cfg.Port):"○  未启动";
            if(waitingForPort) {
                status.Text="●  等待释放端口 "+cfg.Port;
                test.Text="立即重试";
                route.Text="可先在「设置」中设置三个客户端的新端口。";
                diagnostic.Text="入口尚未启动，无法转发流量。";
                for(int i=0;i<3;i++){latency[i].Text="未测速";role[i].Text="—";}
            }
            if(busy) status.Text="●  正在更新…";
            for(int i=0;i<5;i++) {
                StyleButton(modes[i],cfg.Mode==i);
                modes[i].Enabled=!busy;
            }
            preferred.SelectedIndex=cfg.Preferred;
            preferred.Enabled=!busy && (cfg.Mode==2 || cfg.Mode==4);
            preference.Text=cfg.Mode==4?"锁定线路":"首选线路";
            for(int i=0;i<3;i++) {
                line[i].Text=cfg.Protocols[i].ToUpperInvariant()+"   ·   "+cfg.Ports[i];
                locks[i].Enabled=!busy;
                StyleButton(locks[i],cfg.Mode==4 && cfg.Preferred==i);
            }
            updating=false;
        }
        async void Apply(Settings next) {
            if(exiting)return;
            if(busy){pending=next;return;}
            busy=true;Sync();
            bool ok=false;
            try {
                next.Config();
                if(next.Port!=cfg.Port && proxy.Owns())throw new Exception("请先还原系统代理，再更换入口端口。");
                footer.Text="正在应用配置…";
                await Task.Run(delegate {
                    if(engine==null || !engine.Running || next.Port!=cfg.Port) {
                        var fresh=new Engine();
                        try {fresh.Start(Path.Combine(home,"core-"+next.Port),next);}
                        catch {fresh.Dispose();throw;}
                        if(engine!=null)engine.Dispose();
                        engine=fresh;
                    } else engine.Reload(next);
                });
                cfg=next;listeners=null;failures=0;ok=true;waitingForPort=false;
                Tint(diagnostic,Muted);
                diagnostic.Text="测试入口会通过 "+cfg.Port+" 发送请求，上游测速会分别检查三个客户端。";
                Settings.Save(config,cfg);
            } catch(PortBusyException ex) {
                if(engine!=null && engine.Running) {
                    footer.Text="新端口 "+next.Port+" 不可用。当前入口仍为 "+cfg.Port+"，请释放新端口后重新应用。";
                } else {
                    cfg=next;waitingForPort=true;footer.Text=ex.Message;
                    try {Settings.Save(config,cfg);} catch(Exception err){Warn(err.Message);}
                    timer.Start();
                }
            } catch(Exception ex){footer.Text=ex.Message;Reveal();Warn(ex.Message);}
            finally {busy=false;Sync();}
            if(ok && !ClosingNow) {timer.Start();Poll(false);}
        }
        static bool Listening(int port) {
            using(var c=new TcpClient()) {
                try {
                    var result=c.BeginConnect(IPAddress.Loopback,port,null,null);
                    using(var signal=result.AsyncWaitHandle) if(!signal.WaitOne(250)) return false;
                    c.EndConnect(result);
                    return true;
                }catch(SocketException){return false;}
            }
        }
        static string Bytes(long n) {
            if(n<1024) return n+" B";
            if(n>=1073741824) return (n/1073741824.0).ToString("0.00")+" GB";
            if(n>=1048576) return (n/1048576.0).ToString("0.0")+" MB";
            return (n/1024.0).ToString("0.0")+" KB";
        }
        // Queue background results for the WinForms thread only. A posted callback
        // must never build a fresh window handle while the form is closing.
        readonly Timer completion=new Timer {Interval=50};
        void Poll(bool manual,bool throughEntry=false) {
            if(exiting)return;
            if(busy){pendingTest|=manual;pendingCheck|=throughEntry;return;}
            if(engine==null || !engine.Running) {
                timer.Stop();
                try {proxy.Restore();}catch(Exception ex){Warn(ex.Message);}
                Sync();footer.Text="核心已停止，请检查端口后重新启动。";Reveal();return;
            }
            busy=true;
            if(manual){Sync();footer.Text="正在通过三个上游测速…";}
            if(throughEntry){Sync();Tint(diagnostic,Muted);diagnostic.Text="正在通过 127.0.0.1:"+cfg.Port+" 测试实际转发…";}
            int result=0;
            string problem=null;
            var work=Task.Run(delegate {
                    var now=new bool[3];
                    Parallel.For(0,3,i=>now[i]=Listening(cfg.Ports[i]));
                    if(manual || (listeners!=null && !now.SequenceEqual(listeners))) engine.Test(cfg);
                    listeners=now;
                    if(throughEntry) {
                        try {result=engine.CheckEntry(cfg);}
                        catch(WebException ex){problem=ex.Status.ToString();}
                        catch(Exception){problem="无法完成请求";}
                    }
                    return engine.Read();
            });
            EventHandler finished=null;
            finished=delegate {
                if(!work.IsCompleted)return;
                completion.Stop();
                completion.Tick-=finished;
                FinishPoll(work,throughEntry,result,problem);
            };
            completion.Tick+=finished;
            completion.Start();
        }
        void FinishPoll(Task<State> work,bool throughEntry,int result,string problem) {
            try {
                var state=work.GetAwaiter().GetResult();
                if(ClosingNow)return;
                if(throughEntry) {
                    bool success=result>=200 && result<300;
                    Tint(diagnostic,success?Sea:Color.Firebrick);
                    diagnostic.Text=DateTime.Now.ToString("HH:mm:ss")+"    入口 "+cfg.Port+
                        (success?" 测试通过，":" 测试未通过，")+(problem??("HTTP "+result))+
                        (success?"，已验证入口转发。":"。请核对线路、协议和测速地址。");
                }
                failures=0;
                int count=0;
                string primary=cfg.Mode==4?Settings.Names[cfg.Preferred]:
                    cfg.Mode==2?state.Preferred[cfg.Preferred]:state.Fast;
                for(int i=0;i<3;i++) {
                    int d=state.Delay[i];
                    bool good=listeners[i] && d>0;
                    if(good) count++;
                    latency[i].Text=!listeners[i]?"未监听":d<0?"等待测速":d==0?"测速失败":"●  "+d+" ms";
                    Tint(latency[i],good?Sea:d==0 && listeners[i]?Color.Firebrick:Muted);
                    role[i].Text=cfg.Mode==3?(good?"参与均衡":"—"):
                        Settings.Names[i]==primary?(cfg.Mode==4?"已锁定":cfg.UseSmart?"回退首选":cfg.Mode==0?"默认出口":"已选中"):
                        cfg.Mode==4?"—":!good?"—":cfg.Mode==0?"按规则":"备用";
                }
                stats.Text=count+" / 3 可用      "+state.Connections+" 条连接       ↑ "+Bytes(state.Up)+"       ↓ "+Bytes(state.Down);
                if(cfg.UseSmart)savings.Text="直连 "+state.DirectCount+" 次    ·    回退 "+state.FallbackCount+" 次    ·    缓存 "+state.Cached+" 项    ·    直连流量 "+Bytes(state.DirectBytes);
                route.Text=new [] {cfg.UseSmart?"先匹配规则，其余目标先直连，失败后自动走代理。":"域名和进程按规则分配，其余连接走低延迟线路。","延迟相近时保留当前线路，减少频繁切换。",
                    "首选线路失效后自动切换，恢复可用后优先切回。","按目标散列分配连接，同一站点尽量使用相同出口。",
                    "只使用锁定线路，失效时不自动切换。"}[cfg.Mode];
                footer.Text=cfg.Mode==4 && (!listeners[cfg.Preferred] || state.Delay[cfg.Preferred]==0)?
                    "已锁定 "+Settings.Labels[cfg.Preferred]+"（"+cfg.Ports[cfg.Preferred]+"），当前不可用，手动锁定不会自动切换。":
                    count==0?(cfg.UseSmart?"尚无可用代理，仍可直连。请检查客户端、上游端口和测速地址。":"尚无测速成功的线路。请检查客户端、上游端口和测速地址。"):
                    state.Up==0 && state.Down==0?"尚未统计到入口流量。可将单个应用的代理设为 127.0.0.1:"+cfg.Port+"，或点击「测试入口」。":
                    "每 "+cfg.Interval+" 秒测速    ·    "+cfg.TestUrl+"    ·    本次运行累计流量";
            } catch(Exception ex) {
                if(ClosingNow)return;
                footer.Text="读取核心状态失败。"+ex.Message;
                if(++failures>=3) {
                    timer.Stop();
                    try {proxy.Restore();engine.Dispose();}catch(Exception err){Warn(err.Message);}
                    Reveal();
                }
            } finally {
                busy=false;
                if(ClosingNow){pending=null;pendingCheck=pendingTest=false;}
                else Sync();
                if(pending!=null) {
                    var next=pending;pending=null;
                    Apply(next);
                } else if(pendingCheck) {pendingCheck=false;Poll(false,true);}
                else if(pendingTest) {pendingTest=false;Poll(true);}
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(!exiting && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}
            exiting=true;timer.Stop();
            if(busy && e.CloseReason==CloseReason.UserClosing) {
                e.Cancel=true;timer.Stop();
                var later=new Timer {Interval=250};
                later.Tick+=delegate { if(!busy){later.Stop();later.Dispose();Close();} };later.Start();return;
            }
            try {proxy.Restore();}
            catch(Exception ex) {if(e.CloseReason==CloseReason.UserClosing){exiting=false;e.Cancel=true;Warn(ex.Message);return;}}
            timer.Stop();completion.Dispose();timer.Dispose();tray.Visible=false;tray.Dispose();
            if(engine!=null)engine.Dispose();
            base.OnFormClosing(e);
        }
    }
}
