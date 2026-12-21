using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ProxyHub {
    sealed class ProcessDialog : PanelWindow {
        enum Operation { Probe, Start, Stop }
        readonly ProcessRelay relay;
        readonly int entryPort;
        readonly TextBox process;
        readonly NumberField port;
        readonly CheckBox managed,automatic;
        readonly Func<int> prepare;
        readonly Button probe,toggle,close;
        readonly TextBlock address,state,detail,result;
        readonly DispatcherTimer watch=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        bool busy,running;

        public ProcessDialog(ProcessRelay relay,int entryPort,bool dark,Func<int> prepareEntry=null)
            : base("进程代理","\uE8AB",694,548,dark) {
            this.relay=relay;
            this.entryPort=entryPort;
            prepare=prepareEntry;
            state=Label("");state.TextAlignment=TextAlignment.Right;
            process=Field("目标进程名",relay.Name);
            address=Label("127.0.0.1",155);
            port=new NumberField("SOCKS5 端口",relay.Port) {Width=132};
            managed=new CheckBox {Content="用统一入口管理 Skydive",IsChecked=relay.ViaHub};
            automatic=new CheckBox {Content="随 ProxyHub 启动转发",IsChecked=relay.AutoStart};
            detail=Hint("");result=Hint("");
            probe=ActionButton("测试代理",120,delegate {Run(Operation.Probe);});
            close=ActionButton("保存并关闭",130,SaveAndClose);
            toggle=ActionButton("",130,delegate {Run(running?Operation.Stop:Operation.Start);},true);
            Layout(Stack(
                Card(148,Row(40,Heading("进程与出口"),state),
                    Row(32,Small("进程名（包含 .exe）"),Small("本机 SOCKS5",155),Small("端口",132)),
                    Row(40,process,address,port)),
                new Border {Height=14},
                Card(176,Row(40,managed,new Border {Width=4},automatic),
                    Row(26,Small("托管模式沿用统一入口的分流规则，三条上游都需支持 SOCKS5。")),
                    Divider(7),Row(44,Hint("只转发所有同名程序的新 TCP 和 UDP 连接，不含子进程。\n启动 WinDivert 需要 Windows 授权。无需 TUN，系统代理保持原样。")),
                    Row(24,detail)),Row(58,result)),probe,new Border(),close,toggle);
            managed.Checked+=ManagedChanged;
            managed.Unchecked+=ManagedChanged;
            automatic.Checked+=delegate {if(!busy)ShowHint();};
            automatic.Unchecked+=delegate {if(!busy)ShowHint();};
            Sync();
            ShowHint();
            process.TextChanged+=delegate {if(!busy)ShowHint();};
            port.Input.TextChanged+=delegate {if(!busy)ShowHint();};
            watch.Tick+=delegate {
                if(busy)return;
                if(running && relay.Running)detail.Text=relay.Status;
                if(running==relay.Running)return;
                Sync();
                if(running)ShowHint();
                else Report("进程代理已停止。请检查代理和组件后重新启动。","Warning");
            };
            IsVisibleChanged+=delegate {watch.IsEnabled=IsVisible && running;};
            Closed+=delegate {watch.Stop();};
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(busy)e.Cancel=true;};
        }
        void ManagedChanged(object sender,RoutedEventArgs e) {
            if(managed.IsChecked!=true)automatic.IsChecked=false;
            Sync();ShowHint();
        }
        void SaveAndClose() {
            try {
                relay.SavePreferences(process.Text.Trim(),port.Value,entryPort,managed.IsChecked==true,automatic.IsChecked==true);
                Close();
            } catch(Exception ex){Report(ex.Message,"Danger");}
        }
        void Sync() {
            running=relay.Running;
            watch.IsEnabled=IsVisible && running;
            bool ready=running || ProcessRelay.Available;
            state.Text=running?"●  正在转发":ready?"○  未启用":"○  缺少组件";
            state.SetResourceReference(TextBlock.ForegroundProperty,running?"Good":ready?"Muted":"Warning");
            detail.Text=running?relay.Status:ready?"退出 ProxyHub 会停止转发。右上角关闭不保存未应用的选择。":
                @"缺少组件，请在项目目录运行 .\build.ps1 -ProcessProxy";
            detail.SetResourceReference(TextBlock.ForegroundProperty,ready?"Muted":"Warning");
            toggle.Content=running?"停止转发":"启动转发";
            toggle.IsEnabled=!busy && ready;
            probe.IsEnabled=close.IsEnabled=!busy;
            managed.IsEnabled=!busy && !running;
            automatic.IsEnabled=!busy && managed.IsChecked==true && ready;
            process.IsEnabled=port.IsEnabled=!busy && !running && managed.IsChecked!=true;
            address.Text=managed.IsChecked==true?Settings.SkyAddress:"127.0.0.1";
            if(managed.IsChecked==true) {process.Text="Skydive.exe";port.Value=entryPort;}
        }
        void Report(string text,string tone) {
            result.Text=text;
            result.SetResourceReference(TextBlock.ForegroundProperty,tone);
        }
        void ShowHint() {
            Report(automatic.IsChecked==true?"保存后，下次启动会自动请求 Windows 授权。取消授权后本次不再自动重试。":
                running?"关闭此窗口后转发继续。更改进程或端口前，请先停止转发。":
                managed.IsChecked==true?"使用本机专用地址识别 Skydive 流量，未匹配的公网连接优先走代理组。":
                port.MatchesInput(entryPort)?"端口 "+entryPort+" 是统一入口。请打开「用统一入口管理 Skydive」，或填写独立上游端口。":
                "测试只检查本机 SOCKS5 和 UDP 握手，不会连接远端服务。","Muted");
        }
        async void Run(Operation op) {
            if(busy)return;
            string name=process.Text.Trim();
            int target=port.Value;
            bool via=managed.IsChecked==true,auto=automatic.IsChecked==true;
            busy=true;
            Sync();
            try {
                if(op==Operation.Probe) {
                    ProcessRelay.ValidatePath(name,target,entryPort,via,auto);
                    Report("正在测试本机 SOCKS5 和 UDP 握手…","Muted");
                    await Task.Run(delegate {if(via)Prepare();else SocksProbe.Verify(target);});
                    if(!IsClosed)Report("端口 "+target+" 的 SOCKS5 和 UDP 握手通过。尚未验证远端连接。","Good");
                } else if(op==Operation.Start) {
                    ProcessRelay.ValidatePath(name,target,entryPort,via,auto);
                    Report("正在检查代理并启动 WinDivert，请确认管理员授权。","Muted");
                    await Task.Run(()=>relay.Start(name,target,entryPort,via?Prepare():0,auto));
                    if(!IsClosed) {
                        if(relay.Running && relay.SessionOnly)Report("转发已启动。偏好文件不可写，本次规则仅在当前会话有效。","Warning");
                        else if(relay.Running)Report("转发已启动。请在目标程序中重新连接，关闭此窗口后转发继续。","Good");
                        else Report("转发组件启动后退出，请检查驱动和管理员授权。","Danger");
                    }
                } else {
                    Report("正在停止转发…","Muted");
                    await Task.Run(()=>relay.Stop());
                    if(!IsClosed)Report(relay.Running?"转发仍在运行，请重试。":"转发已停止。",relay.Running?"Warning":"Muted");
                }
            } catch(Exception ex) {
                if(!IsClosed)Report(ex.Message,"Danger");
            } finally {
                busy=false;
                if(!IsClosed)Sync();
            }
        }
        int Prepare() {
            if(prepare==null)throw new InvalidOperationException("请等待统一入口就绪后重试。");
            return prepare();
        }
    }
}
