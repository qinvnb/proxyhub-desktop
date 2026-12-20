using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProxyHub {
    sealed class ProcessDialog : Surface {
        enum Operation { Probe, Start, Stop }
        readonly ProcessRelay relay;
        readonly int entryPort;
        readonly ThemeInput process;
        readonly ThemeNumber port;
        readonly ThemeCheck managed,automatic;
        readonly Label address;
        readonly Func<int> prepare;
        readonly ActionButton probe, toggle, close;
        readonly Label state, detail, result;
        readonly Timer watch=new Timer { Interval=1000 };
        bool busy, running;

        public ProcessDialog(ProcessRelay relay,int entryPort,bool amber,Func<int> prepareEntry=null)
            : base(Brand.Name+" · 进程代理",684,558) {
            this.relay=relay;
            this.entryPort=entryPort;
            prepare=prepareEntry;
            StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=false;
            Add(new Wordmark {Font=new Font("Segoe UI",13f,FontStyle.Bold)},26,11,212,36);
            Divider(244,15,1,28);
            L("进程代理",264,12,282,34,Ink,11,true);
            Sheet(0,0,684,58,Ink);
            InstallCaption(58);

            Sheet(22,78,640,146,Color.White);
            L("进程与出口",44,92,280,30,Ink,12,true);
            state=L("",394,92,246,30,Muted,10,true);
            state.TextAlign=ContentAlignment.MiddleRight;
            L("进程名（包含 .exe）",44,132,260,24,Muted,9);
            L("本机 SOCKS5",330,132,154,24,Muted,9);
            L("端口",506,132,134,24,Muted,9);
            process=Add(new ThemeInput {Text=relay.Name,Font=new Font(MonoFontName,10),
                AccessibleName="目标进程名"},44,162,260,36);
            address=L("127.0.0.1",330,162,154,36,Ink,11,true);
            address.Font=new Font(MonoFontName,11,FontStyle.Bold);
            port=Add(new ThemeNumber {Value=relay.Port,AccessibleName="SOCKS5 端口"},506,162,134,36);
            Sheet(22,238,640,180,Color.White);
            managed=Add(new ThemeCheck {Text="用统一入口管理 Skydive",Checked=relay.ViaHub},44,250,278,32);
            automatic=Add(new ThemeCheck {Text="随 ProxyHub 启动转发",Checked=relay.AutoStart},344,250,292,32);
            L("托管模式沿用统一入口的分流规则，三条上游都需支持 SOCKS5。",44,286,596,24,Muted,9);
            Divider(44,321,596);
            L("只转发所有同名程序的新 TCP 和 UDP 连接，不含子进程。",44,331,596,22,Muted,9);
            L("启动 WinDivert 需要 Windows 授权。无需 TUN，系统代理保持原样。",44,354,596,22,Muted,9);
            detail=L("",44,378,596,24,Muted,9);

            result=L("",24,426,636,52,Muted,9.5f);
            probe=B("测试代理",22,494,134,delegate {Run(Operation.Probe);},false,Glyph.Pulse,40);
            close=B("保存并关闭",344,494,158,SaveAndClose,false,Glyph.None,40);
            toggle=B("",518,494,144,delegate {Run(running?Operation.Stop:Operation.Start);},true,Glyph.Power,40);
            managed.CheckedChanged+=delegate {
                if(!managed.Checked)automatic.Checked=false;
                Sync();ShowHint();
            };
            automatic.CheckedChanged+=delegate {if(!busy)ShowHint();};
            ApplyLook(amber);
            Sync();
            ShowHint();
            process.TextChanged+=delegate {if(!busy)ShowHint();};
            foreach(Control field in port.Controls)field.TextChanged+=delegate {if(!busy)ShowHint();};
            watch.Tick+=delegate {
                if(busy)return;
                if(running && relay.Running)detail.Text=relay.Status;
                if(running==relay.Running)return;
                Sync();
                if(running)ShowHint();
                else Report("进程代理已停止。请检查代理和组件后重新启动。",WarnTone);
            };
            VisibleChanged+=delegate {watch.Enabled=Visible && running;};
        }

        void SaveAndClose() {
            try {
                relay.SavePreferences(process.Text.Trim(),port.Value,entryPort,managed.Checked,automatic.Checked);
                Close();
            } catch(Exception ex){Report(ex.Message,Color.Firebrick);}
        }
        void Sync() {
            running=relay.Running;
            watch.Enabled=Visible && running;
            bool ready=running || ProcessRelay.Available;
            state.Text=running?"●  正在转发":ready?"○  未启用":"○  缺少组件";
            Tint(state,running?Sea:ready?Muted:WarnTone);
            detail.Text=running?relay.Status:ready?"退出 ProxyHub 会停止转发。右上角关闭不保存未应用的选择。":
                @"缺少组件，请在项目目录运行 .\build.ps1 -ProcessProxy";
            Tint(detail,ready?Muted:WarnTone);
            toggle.Text=running?"停止转发":"启动转发";
            toggle.Enabled=!busy && ready;
            probe.Enabled=close.Enabled=!busy;
            managed.Enabled=!busy && !running;
            automatic.Enabled=!busy && managed.Checked && ready;
            process.Enabled=port.Enabled=!busy && !running && !managed.Checked;
            address.Text=managed.Checked?Settings.SkyAddress:"127.0.0.1";
            if(managed.Checked) {process.Text="Skydive.exe";port.Value=entryPort;}
        }
        void Report(string text,Color tone) {
            result.Text=text;
            Tint(result,tone);
        }
        void ShowHint() {
            Report(automatic.Checked?"保存后，下次启动会自动请求 Windows 授权。取消授权后本次不再自动重试。":
                running?"关闭此窗口后转发继续。更改进程或端口前，请先停止转发。":
                managed.Checked?"使用本机专用地址识别 Skydive 流量，未匹配的公网连接优先走代理组。":
                port.MatchesInput(entryPort)?"端口 "+entryPort+" 是统一入口。请打开「用统一入口管理 Skydive」，或填写独立上游端口。":
                "测试只检查本机 SOCKS5 和 UDP 握手，不会连接远端服务。",Muted);
        }
        async void Run(Operation op) {
            if(busy)return;
            string name=process.Text.Trim();
            int target=port.Value;
            bool via=managed.Checked,auto=automatic.Checked;
            busy=true;
            Sync();
            try {
                if(op==Operation.Probe) {
                    ProcessRelay.ValidatePath(name,target,entryPort,via,auto);
                    Report("正在测试本机 SOCKS5 和 UDP 握手…",Muted);
                    await Task.Run(delegate {if(via)Prepare();else SocksProbe.Verify(target);});
                    if(!IsDisposed)Report("端口 "+target+" 的 SOCKS5 和 UDP 握手通过。尚未验证远端连接。",Sea);
                } else if(op==Operation.Start) {
                    ProcessRelay.ValidatePath(name,target,entryPort,via,auto);
                    Report("正在检查代理并启动 WinDivert，请确认管理员授权。",Muted);
                    await Task.Run(()=>relay.Start(name,target,entryPort,via?Prepare():0,auto));
                    if(!IsDisposed) {
                        if(relay.Running && relay.SessionOnly)Report("转发已启动。偏好文件不可写，本次规则仅在当前会话有效。",WarnTone);
                        else if(relay.Running)Report("转发已启动。请在目标程序中重新连接，关闭此窗口后转发继续。",Sea);
                        else Report("转发组件启动后退出，请检查驱动和管理员授权。",Color.Firebrick);
                    }
                } else {
                    Report("正在停止转发…",Muted);
                    await Task.Run(()=>relay.Stop());
                    if(!IsDisposed)Report(relay.Running?"转发仍在运行，请重试。":"转发已停止。",relay.Running?WarnTone:Muted);
                }
            } catch(Exception ex) {
                if(!IsDisposed)Report(ex.Message,Color.Firebrick);
            } finally {
                busy=false;
                if(!IsDisposed)Sync();
            }
        }
        int Prepare() {
            if(prepare==null)throw new InvalidOperationException("请等待统一入口就绪后重试。");
            return prepare();
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(busy && e.CloseReason==CloseReason.UserClosing) {
                e.Cancel=true;
                return;
            }
            base.OnFormClosing(e);
        }
        protected override void Dispose(bool disposing) {
            if(disposing)watch.Dispose();
            base.Dispose(disposing);
        }
    }
}
