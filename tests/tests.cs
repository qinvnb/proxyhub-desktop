using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ProxyHub {
    // Limit registry access to this run's temporary keys. Restricted hosts may
    // deny HKCU writes, in which case all opens share a per-key memory store.
    sealed class TestRegistry {
        public static readonly TestRegistry CurrentUser = new TestRegistry();
        readonly Dictionary<string,Key> keys = new Dictionary<string,Key>();
        public sealed class Key : IDisposable {
            readonly RegistryKey real;
            readonly Dictionary<string,object> values;
            public Key(RegistryKey real) {
                this.real=real;
                if(real==null)values=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
            }
            public object GetValue(string name,object fallback=null) {
                if(real!=null)return real.GetValue(name,fallback);
                object value;
                lock(values)return values.TryGetValue(name,out value)?value:fallback;
            }
            public void SetValue(string name,object value,RegistryValueKind kind=RegistryValueKind.Unknown) {
                if(real!=null)real.SetValue(name,value,kind);
                else lock(values)values[name]=value;
            }
            public void DeleteValue(string name,bool strict) {
                if(real!=null)real.DeleteValue(name,strict);
                else lock(values)if(!values.Remove(name) && strict)throw new ArgumentException(name);
            }
            public void Dispose() {if(real!=null)real.Dispose();}
        }
        public Key CreateSubKey(string name) {
            if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"^Software\\ProxyHub(?:Desktop)?Tests-[a-f0-9]{32}\z"))
                throw new ArgumentException("Not a temporary test key", "name");
            try {
                var key=Registry.CurrentUser.CreateSubKey(name);
                keys.Add(name,null);
                return new Key(key);
            } catch(UnauthorizedAccessException) {
            } catch(System.Security.SecurityException) { }
            Console.WriteLine("HKCU write denied. Using isolated in-memory proxy settings.");
            return keys[name]=new Key(null);
        }
        public Key OpenSubKey(string name,bool writable=false) {
            Key key;
            if(!keys.TryGetValue(name,out key))throw new InvalidOperationException("Unknown test key");
            return key??new Key(Registry.CurrentUser.OpenSubKey(name,writable));
        }
        public void DeleteSubKey(string name,bool strict) {
            Key key;
            if(!keys.TryGetValue(name,out key))return;
            if(key==null)Registry.CurrentUser.DeleteSubKey(name,strict);
            keys.Remove(name);
        }
    }
    sealed class Stub : IDisposable {
        TcpListener listener = new TcpListener(IPAddress.Loopback,0);
        public int Port;
        public volatile bool Online = true;
        public int Hits,Deliveries,ConnectDelay;
        public volatile bool RejectConnect;
        public string Reply;
        public int Delay=25;
        public volatile byte[] Payload;
        public Stub() {
            listener.Start();
            Port=((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(delegate() {
                for(;;) {
                    try {
                        var c = listener.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(delegate {
                            try { using(c) {
                                c.ReceiveTimeout=3000;
                                var stream=c.GetStream();
                                var reader = new StreamReader(stream);
                                string first = reader.ReadLine();
                                if (first==null || !Online) return;
                                if (first.StartsWith("CONNECT ")) {
                                    while (!String.IsNullOrEmpty(reader.ReadLine())) {}
                                    if(first.Contains("once.invalid")) {
                                        if(RejectConnect)return;
                                        if(ConnectDelay>0)Thread.Sleep(ConnectDelay);
                                    }
                                    var connect=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                                    stream.Write(connect,0,connect.Length);
                                    first=reader.ReadLine();
                                }
                                if(first==null)return;
                                string header;
                                while (!String.IsNullOrEmpty(header=reader.ReadLine())) first+=" "+header;
                                if(first.Contains("once.invalid")) {
                                    Interlocked.Increment(ref Deliveries);
                                    if(Reply!=null) {
                                        var reply=Encoding.ASCII.GetBytes(Reply);
                                        stream.Write(reply,0,reply.Length);
                                        return;
                                    }
                                }
                                Thread.Sleep(Delay);
                                if (first.Contains("probe.invalid") || first.Contains(AgRoute.Daily) || first.Contains(AgRoute.License))
                                    Interlocked.Increment(ref Hits);
                                var data=Payload;
                                var response=data==null?"204 No Content":"200 OK\r\nContent-Length: "+data.Length;
                                var bytes=Encoding.ASCII.GetBytes("HTTP/1.1 "+response+"\r\nConnection: close\r\n\r\n");
                                stream.Write(bytes,0,bytes.Length);
                                if(data!=null)stream.Write(data,0,data.Length);
                            } } catch (IOException) {}
                        });
                    } catch { return; }
                }
            }) {IsBackground=true}.Start();
        }
        public void Dispose(){listener.Stop();}
    }
    partial class Tests {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetThreadDpiAwarenessContext();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
        static void Click(System.Windows.Controls.Button button) {
            if(!button.IsEnabled)throw new Exception("Disabled action "+button.Name);
            button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        static void CheckSwitches(Desk desk) {
            foreach(string name in new[]{"Priority","Autostart"}) {
                var toggle=desk.Board.Part<System.Windows.Controls.CheckBox>(name);
                bool? original=toggle.IsChecked;
                toggle.IsChecked=!original;
                CheckRestoredFrame(desk);
                toggle.IsChecked=original;
                Check(toggle.IsChecked==original,"switch state "+name);
            }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
        static void CheckTrayStartup(string folder,string testKey,int port) {
            var desk=new Desk(folder,true,testKey) {ShowInTaskbar=false,Opacity=0,ShowActivated=false,
                Left=-4000,Top=-4000,WindowStartupLocation=WindowStartupLocation.Manual};
            var hwnd=new System.Windows.Interop.WindowInteropHelper(desk).EnsureHandle();
            for(int i=0;i<140 && !desk.Board.TextPart("Status").Text.Contains("正在运行");i++){Pump();Thread.Sleep(50);}
            Check(!desk.IsVisible && desk.Board.TextPart("Status").Text.Contains("正在运行"),"hidden startup without showing dashboard");
            Probe(port,"probe.invalid");
            SendMessage(hwnd,0x8001,(IntPtr)1,(IntPtr)0x203);
            Pump();
            Check(desk.IsVisible,"tray double-click reveals existing dashboard");
            desk.Quit();
            for(int i=0;i<140 && !desk.IsClosed;i++){Pump();Thread.Sleep(50);}
            Check(desk.IsClosed && Engine.PortAvailable(port),"tray session exits cleanly");
        }
        internal static void Pump() {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background,new Action(delegate {}));
        }
        static IEnumerable<T> Elements<T>(DependencyObject parent) where T:FrameworkElement {
            foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()) {
                if(child is T)yield return (T)child;
                foreach(var nested in Elements<T>(child))yield return nested;
            }
        }
        static Button ActionFor(Surface panel,string title) {
            return Elements<Button>(panel.View).Single(b=>Equals(b.Content,title));
        }
        static void Choose(MenuItem item) {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
        }
        static int renderDpi=96;
        static System.Windows.Media.Imaging.RenderTargetBitmap Frame(Surface desk) {
            desk.UpdateLayout();
            var root=desk.View;
            if(root.RenderSize!=desk.Design)throw new Exception("Wrong artboard size "+desk.Title);
            int w=(int)Math.Round(root.ActualWidth*renderDpi/96),h=(int)Math.Round(root.ActualHeight*renderDpi/96);
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,renderDpi,renderDpi,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(root);
            return image;
        }
        static void CheckRestoredFrame(Desk desk) {
            // Check the composite image, including every control, for large patches
            // of the opposite palette. Sampling the parent misses stale child pixels.
            var image=Frame(desk);
            int w=image.PixelWidth,h=image.PixelHeight,step=Math.Max(12,w/65);
            var pixels=new byte[4*w*h];
            image.CopyPixels(pixels,w*4,0);
            var palette=desk.Amber?ThemePalette.Night:ThemePalette.Day;
            var power=desk.Board.ActionPart("Power");
            var face=(System.Windows.Controls.Border)power.Template.FindName("box",power);
            var fill=((System.Windows.Media.SolidColorBrush)face.Background).Color;
            var ink=((System.Windows.Media.SolidColorBrush)desk.Board.TextPart("PowerText").Foreground).Color;
            if(fill.R!=palette["Solid"].R || fill.G!=palette["Solid"].G || fill.B!=palette["Solid"].B ||
                ink.R!=palette["OnSolid"].R || ink.G!=palette["OnSolid"].G || ink.B!=palette["OnSolid"].B)
                throw new Exception("Primary action did not switch foreground and fill together");
            for(int y=3;y+step<h;y+=step)for(int x=3;x+step<w;x+=step) {
                int foreign=0;
                for(int yy=y;yy<y+step;yy+=2)for(int xx=x;xx<x+step;xx+=2) {
                    int p=(yy*w+xx)*4;
                    if(pixels[p+3]<245 || (desk.Amber
                        ? pixels[p]>225 && pixels[p+1]>222 && pixels[p+2]>222
                        : pixels[p]<86 && pixels[p+1]<70 && pixels[p+2]<70))foreign++;
                }
                if(foreign*5>step*step)throw new Exception("Mixed palette at "+x+","+y+" dark="+desk.Amber);
            }
            foreach(string name in new[]{"Sidebar","TrafficCard","EntryCard","RoutesCard","AppsCard"}) {
                var panel=desk.Board.Part<System.Windows.Controls.Border>(name);
                if(!panel.IsVisible || panel.Background!=desk.Board.Root.FindResource(name=="Sidebar"?"Rail":"Card"))
                    throw new Exception("Palette out of sync "+name);
            }
        }
        static void CheckDashboardRestore(Desk desk) {
            renderDpi=168;
            foreach(bool dark in new[]{false,true}) {
                desk.ApplyLook(dark);
                for(int i=0;i<2;i++) {
                    desk.WindowState=WindowState.Minimized;
                    Pump();
                    desk.WindowState=WindowState.Normal;
                    Pump();
                    CheckRestoredFrame(desk);
                    desk.Hide();
                    Pump();
                    desk.Show();
                    Pump();
                    CheckRestoredFrame(desk);
                    desk.Activate();
                    Pump();
                    CheckRestoredFrame(desk);
                }
            }
            Check(true,"dashboard frame after minimize, tray and activation at 175% in both themes");
        }
        static void CheckThemeGroup(Desk desk,Options settings,ProcessDialog process,RouteDialog report,FailoverDialog failover) {
            var windows=new Surface[]{settings,process,report,failover};
            foreach(var child in windows)child.Owner=desk;
            var menu=(MenuItem)typeof(Desk).GetField("themeMenu",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(desk);
            var editor=settings.Rules;
            string original=editor.Text;
            editor.Select(2,4);
            var rows=Enumerable.Range(0,10).Select(i=>new RouteRow {
                Process=i==0?"language_server.exe":i==1?"Skydive.exe":"client-"+i+".exe",
                Target=i==0?AgRoute.Daily:"service-"+i+".example.com",
                Rule=i==0?"Antigravity 专用":"域名 example.com",
                Exit=i==0?"Clash Verge  7892":"Phantom  7891",
                Chain=i==0?"Antigravity → Clash":"Fast → Phantom"
            }).ToArray();
            var demo=new RouteReport{Rows=rows,Note="Antigravity   Clash Verge  ·  7892     按服务首选线路",
                Service=new[]{"两个接口 TLS 正常  ·  尚未验证","两个接口 TLS 正常  ·  已发起生成","两个接口 TLS 正常  ·  尚未验证"}};
            report.Display(demo);
            var filter=Elements<TextBox>(report.View).Single();
            filter.Text="7892";
            var pause=ActionFor(report,"暂停刷新");
            Click(pause);
            report.Display(new RouteReport {Note=demo.Note,Rows=new RouteRow[0],Service=demo.Service});
            Check(Elements<TextBlock>(report.View).Any(l=>l.Text=="language_server.exe")
                && !Elements<TextBlock>(report.View).Any(l=>l.Text=="Skydive.exe"),"diagnostic port filter and frozen snapshot");
            try {
                for(int i=0;i<4;i++) {
                    bool previous=desk.Amber;
                    Choose(menu);
                    if(desk.Amber==previous || windows.Any(w=>w.Amber!=desk.Amber || w.Background!=desk.Background))
                        throw new Exception("Tray theme did not reach all open windows");
                    foreach(var w in windows) {
                        w.UpdateLayout();
                        foreach(var field in Elements<TextBox>(w.View))
                            if(field.Background!=w.FindResource("Soft") || field.Foreground!=w.FindResource("Ink"))
                                throw new Exception("Field not synchronized "+w.Title);
                    }
                    if(editor.Text!=original || editor.SelectionStart!=2 || editor.SelectionLength!=4)
                        throw new Exception("Theme changed editor selection");
                    if(filter.Text!="7892" || (string)pause.Content!="恢复刷新")throw new Exception("Lost diagnostics state");
                }
                desk.Hide();
                Choose(menu);
                Check(!desk.IsVisible && windows.All(w=>w.Amber==desk.Amber),"hidden tray theme does not reveal dashboard");
                Choose(menu);
                desk.Show();
                Pump();
                Click(pause);
                report.Display(demo);
                filter.Text="SKYDIVE";
                Check(Elements<TextBlock>(report.View).Any(l=>l.Text=="Skydive.exe"),"diagnostic app search");
                filter.Text="no-such-route";
                Check(Elements<TextBlock>(report.View).Any(l=>l.Text.Contains("无匹配连接")),"diagnostic empty search");
                filter.Text="";
                Click(ActionFor(report,"下一页"));
                Check(Elements<TextBlock>(report.View).Any(l=>l.Text=="client-9.exe"),"diagnostic next page");
                Click(ActionFor(report,"上一页"));
                Check(true,"tray theme across dashboard, settings, relay, diagnostics and editor selection");
            } finally {foreach(var child in windows)child.Owner=null;}
        }
        static void CheckThemeFrames(Desk desk) {
            var button=desk.Board.ActionPart("Theme");
            var bounds=desk.View.RenderSize;
            var times=new long[12];
            for(int i=0;i<times.Length;i++) {
                bool previous=desk.Amber;
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                Click(button);
                times[i]=elapsed.ElapsedMilliseconds;
                if(desk.Amber==previous || desk.Board.TextPart("ThemeIcon").Text!=(desk.Amber?"\uE706":"\uE708"))
                    throw new Exception("Theme did not change");
                CheckRestoredFrame(desk);
                if(bounds!=desk.View.RenderSize)throw new Exception("Theme changed layout");
            }
            Array.Sort(times);
            Console.WriteLine("Theme switch incl. persistence, ms: "+String.Join(",",times));
            Check(true,"12 successive dashboard theme switches with full frame inspection");
        }
        static void CheckModalTheme(Desk desk,Settings cfg) {
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var item=(MenuItem)typeof(Desk).GetField("themeMenu",flags).GetValue(desk);
            bool ok=false;
            var panel=new Options(cfg,desk.Amber) {Opacity=0,Left=-4000,Top=-4000,WindowStartupLocation=WindowStartupLocation.Manual};
            Exception failure=null;
            panel.Loaded+=delegate {
                panel.Dispatcher.BeginInvoke(new Action(delegate {
                    try {
                        bool before=desk.Amber;
                        Choose(item);
                        ok=panel.IsVisible && desk.IsVisible && panel.Amber!=before && panel.Amber==desk.Amber &&
                            desk.Board.TextPart("ThemeIcon").Text==(desk.Amber?"\uE706":"\uE708");
                        Choose(item);
                        ok=ok && panel.Amber==before && desk.Amber==before;
                        panel.Rules.Text="changed";
                        Click(ActionFor(panel,"恢复默认规则"));
                        Check(panel.Rules.Text==new Settings().Rules,"restore default rules");
                        panel.Entry.Value=cfg.Ports[0];
                        bool rejected=false;
                        try {Click(ActionFor(panel,"应用设置"));}catch(InvalidOperationException){rejected=true;}
                        Check(rejected && panel.IsVisible,"settings reject conflicting ports without closing");
                        panel.Entry.Value=cfg.Port;
                        panel.Rules.Text="test.invalid Clash";
                        var choices=Elements<ComboBox>(panel.View).ToArray();
                        choices[0].IsDropDownOpen=true;panel.UpdateLayout();
                        choices[0].SelectedIndex=1;choices[0].IsDropDownOpen=false;
                        choices[3].SelectedIndex=2;
                        Elements<CheckBox>(panel.View).Single().IsChecked=true;
                        Click(ActionFor(panel,"应用设置"));
                    } catch(Exception ex){failure=ex;}
                    finally {if(!panel.IsClosed)panel.Close();}
                }));
            };
            bool saved=(bool)typeof(Surface).GetMethod("ShowPanel",flags).Invoke(desk,new object[]{panel});
            if(failure!=null)throw failure;
            Check(ok,"modal settings tray switch and dashboard theme");
            Check(saved && panel.Result.Rules=="test.invalid Clash" && panel.Result.Protocols[0]=="socks5" &&
                panel.Result.WatchAntigravity && panel.Result.AgPreferred==2 && cfg.Protocols[0]=="http" &&
                cfg.Rules!=panel.Result.Rules,"settings save applies only to the copy");
        }
        static void CheckLayout(PanelWindow form,int dpi,string folder) {
            form.UpdateLayout();
            var controls=Elements<FrameworkElement>(form.View).Where(c=>c.IsVisible).Where(c=>
                (c is Button && !(c.Parent is StackPanel && ((StackPanel)c.Parent).Parent is NumberField)) ||
                c is NumberField || c is ComboBox || c is CheckBox || (c is TextBox && !(c.Parent is NumberField))).ToArray();
            Func<FrameworkElement,Rect> bounds=c=>new Rect(c.TranslatePoint(new Point(),form.View),c.RenderSize);
            var original=controls.Select(bounds).ToArray();
            for(int i=0;i<controls.Length;i++) {
                var a=controls[i];
                if(!new Rect(form.Design).Contains(original[i]))throw new Exception("Outside "+form.Title+" "+a);
                var button=a as Button;
                if(button!=null && button.Content is string) {
                    var label=new TextBlock {Text=(string)button.Content,FontSize=button.FontSize,FontFamily=button.FontFamily,FontWeight=button.FontWeight};
                    label.Measure(new Size(1000,1000));
                    if(label.DesiredSize.Width+button.Padding.Left+button.Padding.Right>button.ActualWidth)
                        throw new Exception("Button clipping "+dpi+" "+button.Content);
                }
                for(int j=0;j<i;j++) {
                    if(original[i].IntersectsWith(original[j]))throw new Exception("Overlap "+form.Title+" "+a+" / "+controls[j]);
                    if(button!=null && controls[j] is Button && original[i].Top<original[j].Bottom && original[j].Top<original[i].Bottom &&
                        Math.Max(original[i].Left-original[j].Right,original[j].Left-original[i].Right)<10)
                        throw new Exception("Button spacing "+button.Content);
                }
            }
            foreach(bool dark in new[]{false,true}) {
                form.ApplyLook(dark);var image=Frame(form);
                Check(original.SequenceEqual(controls.Select(bounds)) && image.PixelWidth==(int)Math.Round(form.Design.Width*dpi/96),
                    (dark?"dark":"light")+" layout "+form.Title+" "+dpi);
                if(dpi==120 && form is Options && !dark)SaveView(form,folder,"light-settings");
            }
        }
        static void CheckDashboardLayout(Desk desk,int dpi,string folder) {
            Pump();
            foreach(bool dark in new[]{false,true}) {
                desk.ApplyLook(dark);
                CheckRestoredFrame(desk);
                var root=desk.Board.Root;
                foreach(var action in new[]{"Minimize","Close","Copy","Settings","Relay","Report","Health","Power","Theme","Check","Speed"}
                    .Select(desk.Board.ActionPart).Concat(desk.Board.Modes).Concat(desk.Board.Locks).Concat(desk.Board.Launch)) {
                    var center=action.TranslatePoint(new System.Windows.Point(action.ActualWidth/2,action.ActualHeight/2),root);
                    var hit=root.InputHitTest(center) as System.Windows.DependencyObject;
                    if(hit==null || (hit!=action && !action.IsAncestorOf(hit)))
                        throw new Exception("Action obscured "+action.Name+" at "+dpi);
                }
            }
            Check(true,"dashboard palette and hit testing "+dpi);
            if(dpi==96 || dpi==192)SaveView(desk,folder,"main-"+dpi);
        }
        static void CheckModes(Desk desk,string folder) {
            var board=desk.Board;
            foreach(int mode in new[]{4,2,1,3,0}) {
                Click(mode==4?board.Locks[1]:board.Modes[mode]);
                for(int i=0;i<200;i++) {
                    Pump();
                    if(board.Modes[mode].IsEnabled && (string)board.Modes[mode].Tag=="active")break;
                    Thread.Sleep(25);
                }
                var selected=Settings.Load(Path.Combine(folder,"settings.json"));
                Check(selected.Mode==mode && board.Modes.Count(b=>(string)b.Tag=="active")==1 &&
                    (string)board.Modes[mode].Tag=="active" && board.ActionPart("Preferred").IsVisible==(mode==4 || mode==2) &&
                    (mode!=4 || selected.Preferred==1 && (string)board.Locks[1].Tag=="active"),"mode action and preference "+mode);
                CheckRestoredFrame(desk);
            }
        }
        static void CheckDashboardHistory(Desk desk,string folder) {
            // Demo values only for the documentation images in the isolated UI suite.
            var board=desk.Board;
            board.Reset();
            for(int i=0;i<47;i++) {
                double up=Math.Round(3.4+1.7*Math.Sin(i*.56)+i%7*.34,1);
                double down=Math.Round(12+5*Math.Cos(i*.45)+i%5*1.1+1.5*Math.Sin(i*1.39),1);
                board.Sample(3,32,(long)(up*1048576),(long)(down*1048576),up+" MB/s",down+" MB/s","累计 86 MB","累计 1.3 GB");
            }
            Check(board.SampleCount==30,"bounded rolling history");
            board.Status("正在运行","Good","系统代理未启用");
            board.Write("PowerText","接管系统代理");
            board.Write("Endpoint","127.0.0.1:7890");
            board.Write("RelayRoute","Skydive.exe   →   统一入口 7890");
            board.ColorText("RelayRoute","Good");
            board.Write("RelayDetail","已启动，等待该进程新建连接。  ·  随应用启动");
            board.ActionPart("Relay").Content="管理转发";
            board.Write("Diagnostic","可通过端口 7890 验证转发，不会更改系统代理。");
            board.ColorText("Diagnostic","Muted");
            board.Write("Savings","直连 124 次   ·   回退 2 次   ·   缓存 18 项   ·   36 MB");
            board.Footer("Antigravity   Clash Verge  ·  7892     按服务首选线路");
            for(int i=0;i<3;i++)board.Protocol[i].Text="SOCKS5   ·   "+(7891+i);
            board.Lane(0,"86 ms",3,"Good","回退首选",true);
            board.Lane(1,"138 ms",3,"Good","按规则",false);
            board.Lane(2,"246 ms",2,"Warning","按规则",false);
            desk.ApplyLook(false);
            Check(board.ActionPart("Theme").ToolTip.ToString().Contains("深色"),"light frame has dark action");
            SaveView(desk,folder,"preview-light");
            desk.ApplyLook(true);
            Check(board.ActionPart("Theme").ToolTip.ToString().Contains("浅色"),"dark frame has light action");
            SaveView(desk,folder,"preview-dark");
            board.Reset();
            Check(board.SampleCount==0,"clear metric history between sessions");
        }
        static void SaveView(Surface form,string folder,string name) {
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Frame(form)));
            using(var stream=File.Create(Path.Combine(folder,name+".png")))encoder.Save(stream);
        }
        sealed class SplitHeader : MemoryStream {
            public SplitHeader(byte[] data):base(data) {}
            public override Task<int> ReadAsync(byte[] data,int offset,int count,CancellationToken cancel) {
                return base.ReadAsync(data,offset,Math.Min(count,3),cancel);
            }
        }
        static void CheckFastPaths() {
            var cfg=new Settings();
            var other=cfg.Copy();
            other.Ports[0]=1;other.Protocols[0]="socks5";
            Check(cfg.Ports[0]!=1 && cfg.Protocols[0]=="http" && cfg.Rules==other.Rules,"settings copy isolation");
            var local=new TcpListener(IPAddress.Loopback,0);
            var any=new TcpListener(IPAddress.Any,0);
            try {
                local.Start();any.Start();
                var ports=new[]{((IPEndPoint)local.LocalEndpoint).Port,((IPEndPoint)any.LocalEndpoint).Port};
                Check(Peer.Listening(ports).All(found=>found) && !local.Pending() && !any.Pending(),"passive listener detection");
                any.Stop();
                Check(Peer.Listening(ports).SequenceEqual(new[]{true,false}),"listener disappears");
            } finally {local.Stop();any.Stop();}
            if(Socket.OSSupportsIPv6) {
                var dual=new TcpListener(IPAddress.IPv6Any,0);
                try {
                    dual.Server.DualMode=true;dual.Start();
                    Check(Peer.Listening(new[]{((IPEndPoint)dual.LocalEndpoint).Port})[0],"dual-stack listener");
                } finally {dual.Stop();}
            }
            const string ok="HTTP/1.1 200 OK\r\nX-Test: data\r\n\r\n";
            using(var input=new MemoryStream(Encoding.ASCII.GetBytes(ok+"early data"))) {
                var extra=SmartRoute.ReadConnect(input).GetAwaiter().GetResult();
                Check(Encoding.ASCII.GetString(extra.Array,extra.Offset,extra.Count)=="early data","preserve coalesced tunnel bytes");
            }
            using(var input=new SplitHeader(Encoding.ASCII.GetBytes(ok+"payload"))) {
                var extra=SmartRoute.ReadConnect(input).GetAwaiter().GetResult();
                string prefix=Encoding.ASCII.GetString(extra.Array,extra.Offset,extra.Count);
                Check(prefix+new StreamReader(input).ReadToEnd()=="payload","CONNECT terminator split across reads");
            }
            foreach(var invalid in new[]{"HTTP/1.1 403 Forbidden\r\n\r\n",ok.TrimEnd(),ok.Replace("data",new string('x',8192))}) {
                bool rejected=false;
                try {using(var input=new MemoryStream(Encoding.ASCII.GetBytes(invalid)))SmartRoute.ReadConnect(input).GetAwaiter().GetResult();}
                catch(IOException){rejected=true;}
                Check(rejected,"reject invalid CONNECT response");
            }
            long up,down; int connCount;
            Check(Engine.TryParseConnections("{\"uploadTotal\":1234,\"downloadTotal\":5678,\"connections\":null}",out up,out down,out connCount)
                && up==1234 && down==5678 && connCount==0,"fast connections parser null list");
            string sampleConn="{\"downloadTotal\":9001,\"uploadTotal\":420,\"connections\":[{\"id\":\"1\",\"metadata\":{\"host\":\"a{b}c\\\"d\"},\"chains\":[\"Fast\"]},{\"id\":\"2\",\"metadata\":{\"host\":\"x.com\"}}]}";
            Check(Engine.TryParseConnections(sampleConn,out up,out down,out connCount)
                && up==420 && down==9001 && connCount==2,"fast connections parser nested strings");
        }
        static void CheckMigration(string dir) {
            string file=Path.Combine(dir,"legacy.json");
            Settings.Save(file,new {Port=17890,Ports=new[]{7890,7891,7892},Mode=2,Rules="example.com Phantom"});
            var s=Settings.Load(file);
            Check(s.Port==7891 && s.Ports.SequenceEqual(new[]{7890,7892,7903}) && s.Mode==2 && s.Rules=="example.com Phantom","migrate legacy defaults and preserve rules");
            Settings.Save(file,new {PortRevision=1,Port=7890,Ports=new[]{7901,7902,7903},Mode=4,Preferred=0});
            s=Settings.Load(file);
            Check(s.Port==7891 && s.Ports.SequenceEqual(new[]{7890,7892,7903}) && s.Mode==4 && s.Preferred==0,"migrate production layout and preserve lock");
            s.Port=17890;
            Settings.Save(file,s);
            Check(Settings.Load(file).Port==17890,"preserve subsequent port edits");
            Settings.Save(file,new {PortRevision=2,Port=7890,Ports=new[]{7891,7892,7903},Mode=0,Rules="example.com Clash"});
            s=Settings.Load(file);
            Check(s.Port==7890 && s.Ports[0]==7891 && s.UseSmart && s.Rules=="example.com Clash","preserve current swapped ports and rules");
        }
        internal static void Check(bool ok,string label) {
            if(!ok) throw new Exception(label);
            Console.WriteLine("PASS "+label);
        }
        static void Probe(int port,string domain) {
            using (var c=new TcpClient("127.0.0.1",port)) {
                c.ReceiveTimeout=5000;
                var s=c.GetStream();
                var bytes=Encoding.ASCII.GetBytes("GET http://"+domain+"/ HTTP/1.1\r\nHost: "+domain+"\r\nConnection: close\r\n\r\n");
                s.Write(bytes,0,bytes.Length);
                string response=new StreamReader(s).ReadLine();
                if(response==null || !response.Contains("204")) throw new Exception("no 204: "+response);
            }
        }
        static void CheckSmart(Settings cfg,Engine e) {
            using(var origin=new Stub()) {
                int lookups=0;
                e.Smart.Resolve=host=>{
                    Interlocked.Increment(ref lookups);
                    if(host=="slow.invalid")return new TaskCompletionSource<IPAddress[]>().Task;
                    return Task.FromResult(host=="site.invalid"?new[]{IPAddress.Loopback}:new IPAddress[0]);
                };
                cfg.DirectTimeout=600;
                e.Reload(cfg);
                e.Test(cfg);
                var before=e.Read();
                Probe(cfg.Port,"site.invalid:"+origin.Port);
                Probe(cfg.Port,"site.invalid:"+origin.Port);
                var online=e.Read();
                Check(online.DirectCount==before.DirectCount+2 && online.DirectBytes>0 && lookups==1 && online.CacheHits>before.CacheHits,"direct first and positive cache");
                Parallel.For(0,8,new ParallelOptions{MaxDegreeOfParallelism=4},i=>Probe(cfg.Port,"site.invalid:"+origin.Port));
                Check(lookups==1 && e.Read().DirectCount==online.DirectCount+8,"concurrent direct cache hits");
                Probe(cfg.Port,"slow.invalid");
                Probe(cfg.Port,"slow.invalid");
                var failed=e.Read();
                Check(failed.FallbackCount==online.FallbackCount+2 && lookups==2,"timeout fallback and negative cache");
                DateTime now=DateTime.UtcNow.AddMinutes(3);
                e.Smart.Now=()=>now;
                Check(e.Read().Cached==1,"negative decisions expire earlier");
                now=now.AddMinutes(15);
                Probe(cfg.Port,"site.invalid:"+origin.Port);
                Check(lookups==3,"recheck after direct cache expiry");
                e.ClearCache();
                Check(e.Read().Cached==0,"clear volatile cache");
                Probe(cfg.Port,"site.invalid:"+origin.Port);
                Check(lookups==4,"fresh resolution after reset");
                var payload=new byte[1024*1024+17];
                new Random(7).NextBytes(payload);
                origin.Payload=payload;
                using(var web=new WebClient {Proxy=new WebProxy("127.0.0.1",cfg.Port)}) {
                    var received=web.DownloadData("http://site.invalid:"+origin.Port+"/data");
                    Check(received.SequenceEqual(payload),"full 1 MiB + 17 byte transfer across reused buffers");
                }
                origin.Payload=null;
                cfg.DirectFirst=false;e.Reload(cfg);
                Probe(cfg.Port,"site.invalid:"+origin.Port);
                Check(lookups==4,"disable direct first");
                cfg.DirectFirst=true;e.Reload(cfg);
            }
        }
        static void CheckWindows(string folder) {
            string key=@"Software\ProxyHubTests-"+Guid.NewGuid().ToString("N");
            var root=TestRegistry.CurrentUser;
            try {
                using(var k=root.CreateSubKey(key)) {
                    var sys=new SystemProxy(folder,key);
                    k.SetValue("ProxyEnable",1);k.SetValue("ProxyServer","http://127.0.0.1:7890");
                    Check(sys.Describe(7891).Contains("7890") && sys.Describe(7890).Contains("指向本入口"),"distinguish Windows proxy from entry");
                    sys.Apply(25741);
                    Check(sys.Owns(),"takeover in temporary registry key");
                    sys.Restore();
                    Check((string)k.GetValue("ProxyServer")=="http://127.0.0.1:7890","restore");
                    sys.Apply(25741);
                    k.SetValue("ProxyServer","127.0.0.1:7891");
                    sys.Restore();
                    Check((string)k.GetValue("ProxyServer")=="127.0.0.1:7891","preserve other client changes");
                }
            } finally {root.DeleteSubKey(key,false);}
        }
        [STAThread]
        static int Main() {
            string desktopKey=@"Software\ProxyHubDesktopTests-"+Guid.NewGuid().ToString("N");
            var registry=TestRegistry.CurrentUser;
            try {
                TestSuites.Run();
                registry.CreateSubKey(desktopKey).Dispose();
                CheckFastPaths();
                SkyRouteTests.Run();
                using(var a=new Stub()) using(var b=new Stub()) using(var c=new Stub()) using(var e=new Engine()) {
                    var cfg=new Settings {Ports=new[]{a.Port,b.Port,c.Port}, Protocols=new[]{"http","http","http"},
                        TestUrl="http://test.invalid/ok",Rules="probe.invalid Clash",Port=25741};
                    string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"core");
                    e.Start(folder,cfg);
                    Check(e.Report().Rows!=null,"live diagnostic snapshot from isolated core");
                    AgTests.Run(folder);
                    CheckSmart(cfg,e);
                    CheckFailover(cfg,e,a,b,c);
                    CheckServices(cfg,e,a,b,c,folder);
                    e.Test(cfg);
                    Thread.Sleep(350);
                    var state=e.Read();
                    Check(e.CheckEntry(cfg)==204,"actual gateway test");
                    Thread.Sleep(300);
                    var after=e.Read();
                    Check(after.Up>state.Up && after.Down>state.Down,"entry test counts bytes in both directions");
                    var idle=e.Read(false);
                    Check(after.HasTraffic && !idle.HasTraffic && idle.Up==0 && idle.Down==0 &&
                        idle.Fast==after.Fast && idle.Delay.SequenceEqual(after.Delay),"tray keeps route health without connection details");
                    Console.WriteLine("delay "+String.Join(",",state.Delay));
                    long attempts=e.Read().Probes;
                    Probe(cfg.Port,"probe.invalid");
                    Check(b.Hits==1 && e.Read().Probes==attempts,"explicit smart rule bypasses direct probe");
                    cfg.Mode=4; cfg.Preferred=2;
                    e.Reload(cfg);
                    Probe(cfg.Port,"probe.invalid");
                    Check(c.Hits==1,"manual lock");
                    cfg.Mode=2;cfg.Preferred=0;
                    a.Online=false;
                    e.Reload(cfg);
                    Thread.Sleep(350);
                    e.Test(cfg);
                    Thread.Sleep(300);
                    state=e.Read();
                    Console.WriteLine("after outage "+String.Join(",",state.Delay)+" "+String.Join(",",state.Preferred));
                    Probe(cfg.Port,"probe.invalid");
                    Check(b.Hits==2,"fallback");
                    a.Online=true;
                    Thread.Sleep(150);
                    e.Test(cfg);
                    Probe(cfg.Port,"probe.invalid");
                    Check(a.Hits==1,"recover");
                    cfg.Mode=1;
                    a.Delay=c.Delay=250;
                    e.Reload(cfg);
                    // Reload can leave an earlier health sample in flight. Wait for the new ordering.
                    for(int attempt=0;attempt<6;attempt++) {
                        Thread.Sleep(400);
                        e.Test(cfg);
                        state=e.Read();
                        if(state.Delay[0]>180 && state.Delay[1]<150 && state.Delay[2]>180 && state.Fast=="Clash")break;
                    }
                    Console.WriteLine("after delay change "+String.Join(",",state.Delay)+" "+state.Fast);
                    Check(state.Fast=="Clash","lowest delay");
                    Probe(cfg.Port,"probe.invalid");
                    Check(b.Hits==3,"fast forwarding");
                    a.Delay=c.Delay=25;
                    cfg.Mode=3;
                    e.Reload(cfg);e.Test(cfg);
                    int hits=a.Hits+b.Hits+c.Hits;
                    Probe(cfg.Port,"probe.invalid");
                    Check(a.Hits+b.Hits+c.Hits==hits+1,"balanced forwarding");
                    cfg.Mode=0;cfg.Rules="@tests.exe v2rayN";
                    e.Reload(cfg);e.Test(cfg);
                    hits=c.Hits;
                    Probe(cfg.Port,"probe.invalid");
                    Check(c.Hits==hits+1,"process match");
                    bool rejected=false;
                    try {cfg.Port=a.Port;cfg.Config();} catch(Exception){rejected=true;}
                    Check(rejected,"reject port loop");
                    CheckWindows(folder);
                    CheckMigration(folder);
                    var initial = new Settings();
                    initial.TestUrl=cfg.TestUrl;
                    initial.Ports=cfg.Ports;initial.Port=25741;
                    initial.Protocols=cfg.Protocols;
                    e.Reload(initial);
                    Check(e.Read().Preferred.Length==3,"default rules");
                    int beforeB=b.Hits,beforeC=c.Hits;
                    Probe(initial.Port,AgRoute.Daily);
                    Check(b.Hits==beforeB+1,"Antigravity main domain avoids direct route");
                    e.SimulateDenial(folder);
                    e.Read(false);
                    Probe(initial.Port,AgRoute.License);
                    Probe(initial.Port,AgRoute.Daily);
                    Check(c.Hits==beforeC+2,"Antigravity both domains switched in real core");
                    Probe(initial.Port,"gemini.google.com");
                    Check(e.Read().Preferred[1]=="Clash","independent Gemini route");
                    e.Dispose();
                    initial.Port=Enumerable.Range(25742,64).First(p=>!cfg.Ports.Contains(p) && Engine.PortAvailable(p));
                    using(var udpHeld=new UdpClient(new IPEndPoint(IPAddress.Loopback,initial.Port)))
                        Check(!Engine.PortAvailable(initial.Port),"UDP collision blocks mixed port retry");
                    Settings.Save(Path.Combine(folder,"settings.json"),initial);
                    Settings.Save(Path.Combine(folder,"appearance.json"),new Appearance {Amber=true});
                    Surface.CreateApplication().ShutdownMode=ShutdownMode.OnExplicitShutdown;
                    AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs ev) {
                        var err=ev.ExceptionObject as System.ComponentModel.Win32Exception;
                        Console.WriteLine("Unhandled "+ev.ExceptionObject.GetType().Name+(err==null?"":" code="+err.NativeErrorCode+" message="+err.Message));
                        if(err!=null) Console.WriteLine(err.StackTrace);
                    };
                    Check(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(),new IntPtr(-4)),"per monitor DPI v2 process");
                    CheckHealthWindow(folder);
                    var held=new TcpListener(IPAddress.Loopback,initial.Port);
                    held.ExclusiveAddressUse=true;
                    held.Start();
                    var d=new Desk(folder,false,desktopKey);
                    var opt=new Options(initial);
                    var failover=new FailoverDialog(null,true);
                    var report=new RouteDialog(null,new Settings{Ports=new[]{7891,7892,7893}},true);
                    using(var relay=new ProcessRelay(folder)) {
                        var processDialog=new ProcessDialog(relay,initial.Port,true);
                        var num=new NumberField("interval",99999,15,3600);
                        Check(num.Value==3600,"number clamps above max");
                        num.Value=1;
                        Check(num.Value==15,"number clamps below min");
                        Check(Elements<TextBox>(opt.View).Any(t=>t.Text==initial.TestUrl),"test URL roundtrip");
                        foreach(var form in new Surface[]{d,opt,processDialog,report,failover}) {
                            form.ShowInTaskbar=false;
                            form.WindowStartupLocation=WindowStartupLocation.Manual;
                            form.Left=form.Top=-4000;
                            form.Opacity=0;
                            form.ShowActivated=false;
                            form.Show();
                        }
                        for(int i=0;i<20;i++){Pump();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("等待释放端口"),"wait without taking over occupied port");
                        held.Stop();
                        for(int i=0;i<120;i++){Pump();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("正在运行"),"desktop core startup");
                        Click(d.Board.ActionPart("Check"));
                        for(int i=0;i<35;i++){Pump();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Diagnostic").Text.Contains("测试通过"),"entry test from dashboard");
                        for(int i=0;i<60 && !d.Board.TextPart("Status").Text.Contains("正在运行");i++){Pump();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("正在运行"),"dashboard ready after test");
                        d.CheckExitRollback();
                        var original=File.ReadAllText(Path.Combine(folder,"settings.json"));
                        var entryField=Elements<NumberField>(processDialog.View).Single();
                        var portInput=entryField.Input;
                        portInput.Text="";
                        Check(portInput.Text=="","relay port hints never commit incomplete edits");
                        portInput.Text=initial.Port.ToString();
                        Check(Elements<TextBlock>(processDialog.View).Any(l=>l.Text.Contains("是统一入口")),"process proxy highlights entry conflict");
                        entryField.Value=relay.Port;
                        Check(d.Amber && opt.Amber,"dark theme on both surfaces");
                        Check((string)d.Board.ActionPart("Relay").Content=="进程代理" &&
                              ActionFor(processDialog,"启动转发").IsEnabled==ProcessRelay.Available &&
                              !relay.Running,"process proxy manual start only");
                        Check(d.Title=="ProxyHub Desktop" && opt.Title.StartsWith(d.Title) &&
                            d.WindowStyle==WindowStyle.None && opt.WindowStyle==d.WindowStyle,"brand and integrated headers");
                        Check(d.Board.ActionPart("Minimize")!=null && d.Board.ActionPart("Close")!=null && opt.Dismiss.IsEnabled,"window actions");
                        Click(d.Board.ActionPart("Power"));
                        Check(new SystemProxy(folder,desktopKey).Owns(),"desktop takes over isolated proxy");
                        renderDpi=120;
                        Check(d.View==d.Board.Root,"one dashboard surface");
                        Click(d.Board.ActionPart("Theme"));
                        Check(!d.Amber && !Appearance.Read(folder),"persist light theme");
                        CheckSwitches(d);
                        SaveView(d,folder,"light");
                        Click(d.Board.ActionPart("Theme"));
                        Check(d.Amber && Appearance.Read(folder) && File.ReadAllText(Path.Combine(folder,"settings.json"))==original,"persist amber without network settings writes");
                        CheckSwitches(d);
                        var managed=Elements<CheckBox>(processDialog.View).First();
                        var automatic=Elements<CheckBox>(processDialog.View).Last();
                        managed.IsChecked=true;
                        Check(!entryField.IsEnabled && entryField.Value==initial.Port && automatic.IsEnabled==ProcessRelay.Available,"managed relay locks entry");
                        automatic.IsChecked=true;managed.IsChecked=false;
                        Check(entryField.IsEnabled && automatic.IsChecked==false,"independent relay resets autostart");
                        entryField.Value=relay.Port;
                        Click(ActionFor(failover,"刷新"));Click(ActionFor(failover,"清除全部熔断"));
                        Check(Elements<TextBox>(failover.View).All(t=>t.IsReadOnly && t.Text.Length>0),"circuit panel handles stopped engine");
                        CheckThemeFrames(d);
                        CheckThemeGroup(d,opt,processDialog,report,failover);
                        CheckModalTheme(d,initial);
                        CheckDashboardRestore(d);
                        Probe(initial.Port,"probe.invalid");
                        Check((string)d.Board.Modes[0].Tag=="active","selected mode preserved");
                        d.Fit(new Size(1366/1.5,728/1.5));
                        Check(d.Width<Dashboard.DesignWidth && d.Height*1.5<728,"small screen fit");
                        CheckRestoredFrame(d);
                        d.Fit(SystemParameters.WorkArea.Size);
                        foreach(int dpi in new[]{96,120,144,168,192,120}) {
                            renderDpi=dpi;
                            Check(Frame(d).PixelWidth==(Dashboard.DesignWidth*dpi+48)/96 && Frame(opt).PixelWidth==(int)Math.Round(opt.Design.Width*dpi/96),"DPI layout "+dpi);
                            CheckDashboardLayout(d,dpi,folder);
                            CheckLayout(opt,dpi,folder);
                            CheckLayout(failover,dpi,folder);
                            if(dpi==120)SaveView(failover,folder,"failover");
                            CheckLayout(report,dpi,folder);
                            if(dpi==120) {
                                SaveView(report,folder,"routing-report");
                                report.ApplyLook(false);SaveView(report,folder,"routing-light");report.ApplyLook(true);
                            }
                            CheckLayout(processDialog,dpi,folder);
                            if(dpi==120)SaveView(processDialog,folder,"process-proxy");
                        }
                        SaveView(d,folder,"main");
                        SaveView(opt,folder,"settings");
                        var defaults=new Settings {Ports=new[]{7891,7892,7893},Protocols=new[]{"socks5","socks5","socks5"}};
                        var preview=new Options(defaults,false) {Opacity=0,Left=-4000,Top=-4000,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual};
                        preview.Show();
                        SaveView(preview,folder,"settings-preview");
                        preview.ApplyLook(true);
                        SaveView(preview,folder,"settings-preview-dark");
                        preview.Close();
                        CheckModes(d,folder);
                        CheckDashboardHistory(d,folder);
                        Console.WriteLine("rendered, closing windows");
                        Click(opt.Dismiss);
                        Check(!opt.IsVisible,"settings close");
                        processDialog.Close();report.Close();failover.Close();
                        Click(d.Board.ActionPart("Minimize"));
                        Check(d.WindowState==WindowState.Minimized,"minimize");
                        d.WindowState=WindowState.Normal;
                        Click(d.Board.ActionPart("Close"));
                        Check(!d.IsVisible && !d.IsClosed,"close to tray");
                        Probe(initial.Port,"probe.invalid");
                        Check(true,"entry still routes from tray");
                        d.Show();
                        var speed=d.Board.ActionPart("Speed");
                        Click(speed);
                        Check(!speed.IsEnabled,"speed test started");
                        d.Quit();
                        Check(!d.IsClosed,"exit waits for in-flight test");
                        for(int i=0;!d.IsClosed && i<140;i++){Pump();Thread.Sleep(50);}
                        Check(d.IsClosed && Engine.PortAvailable(initial.Port),"desktop shutdown after entry test");
                    }
                    Check(!new SystemProxy(folder,desktopKey).Owns(),"desktop restores isolated proxy");
                    CheckTrayStartup(folder,desktopKey,initial.Port);
                }
                return 0;
            } catch(Exception ex) { Console.WriteLine(ex.GetType().Name+" "+ex.GetBaseException().Message); Console.WriteLine(ex.StackTrace); return 1; }
            finally {registry.DeleteSubKey(desktopKey,false);}
        }
    }
}
