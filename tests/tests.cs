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
        public int Hits;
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
                                    var connect=Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                                    stream.Write(connect,0,connect.Length);
                                    first=reader.ReadLine();
                                }
                                if(first==null)return;
                                string header;
                                while (!String.IsNullOrEmpty(header=reader.ReadLine())) first+=" "+header;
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
    class Tests {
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
        static extern bool GetUpdateRect(IntPtr window, IntPtr rect, bool erase);
        static System.Windows.Media.Imaging.RenderTargetBitmap Frame(Desk desk) {
            desk.PerformLayout();
            var root=desk.Board.Root;
            root.UpdateLayout();
            int w=desk.ClientSize.Width,h=desk.ClientSize.Height;
            if(desk.Board.Bounds!=desk.ClientRectangle || root.ActualWidth<=0 || root.ActualHeight<=0)
                throw new Exception("Dashboard does not cover client");
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(w,h,w*96.0/root.ActualWidth,h*96.0/root.ActualHeight,
                System.Windows.Media.PixelFormats.Pbgra32);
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
            desk.RenderAt(168);
            foreach(bool dark in new[]{false,true}) {
                desk.ApplyLook(dark);
                for(int i=0;i<2;i++) {
                    desk.WindowState=System.Windows.Forms.FormWindowState.Minimized;
                    System.Windows.Forms.Application.DoEvents();
                    desk.WindowState=System.Windows.Forms.FormWindowState.Normal;
                    System.Windows.Forms.Application.DoEvents();
                    CheckRestoredFrame(desk);
                    desk.Hide();
                    System.Windows.Forms.Application.DoEvents();
                    desk.Show();
                    System.Windows.Forms.Application.DoEvents();
                    CheckRestoredFrame(desk);
                    desk.Activate();
                    System.Windows.Forms.Application.DoEvents();
                    CheckRestoredFrame(desk);
                }
            }
            Check(true,"dashboard frame after minimize, tray and activation at 175% in both themes");
        }
        static void CheckThemeGroup(Desk desk,Options settings,ProcessDialog process,RouteDialog report) {
            var windows=new Surface[]{settings,process,report};
            foreach(var child in windows)desk.AddOwnedForm(child);
            var menu=(System.Windows.Forms.ToolStripMenuItem)typeof(Desk).GetField("themeMenu",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(desk);
            var editor=settings.Controls.OfType<ThemeInput>().First(t=>t.Multiline)
                .Controls.OfType<System.Windows.Forms.TextBox>().Single();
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
            var filter=report.Controls.OfType<ThemeInput>().Single();
            filter.Text="7892";
            var pause=report.Controls.OfType<ActionButton>().Single(b=>b.Text=="暂停刷新");
            pause.PerformClick();
            report.Display(new RouteReport {Note=demo.Note,Rows=new RouteRow[0],Service=demo.Service});
            Check(report.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text=="language_server.exe")
                && !report.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text=="Skydive.exe"),"diagnostic port filter and frozen snapshot");
            try {
                for(int i=0;i<4;i++) {
                    bool previous=desk.Amber;
                    menu.PerformClick();
                    if(desk.Amber==previous || windows.Any(w=>w.Amber!=desk.Amber || w.BackColor!=desk.BackColor))
                        throw new Exception("Tray theme did not reach all open windows");
                    foreach(var w in windows) {
                        if(w.Controls.OfType<CaptionButton>().Single().BackColor!=(desk.Amber?Surface.Header:System.Drawing.Color.White))
                            throw new Exception("Caption not synchronized "+w.Text);
                        foreach(System.Windows.Forms.Control c in w.Controls)
                            if(c.Visible && GetUpdateRect(c.Handle,IntPtr.Zero,false))throw new Exception("Deferred dialog paint "+w.Text+" "+c.Text);
                    }
                    if(editor.Text!=original || editor.SelectionStart!=2 || editor.SelectionLength!=4)
                        throw new Exception("Theme changed editor selection");
                    if(filter.Text!="7892" || pause.Text!="恢复刷新")throw new Exception("Lost diagnostics state");
                }
                desk.Hide();
                menu.PerformClick();
                Check(!desk.Visible && windows.All(w=>w.Amber==desk.Amber),"hidden tray theme does not reveal dashboard");
                menu.PerformClick();
                desk.Show();
                System.Windows.Forms.Application.DoEvents();
                pause.PerformClick();
                report.Display(demo);
                filter.Text="SKYDIVE";
                Check(report.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text=="Skydive.exe"),"diagnostic app search");
                filter.Text="no-such-route";
                Check(report.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("无匹配连接")),"diagnostic empty search");
                filter.Text="";
                report.Controls.OfType<ActionButton>().Single(b=>b.Text=="下一页").PerformClick();
                Check(report.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text=="client-9.exe"),"diagnostic next page");
                report.Controls.OfType<ActionButton>().Single(b=>b.Text=="上一页").PerformClick();
                Check(true,"tray theme across dashboard, settings, relay, diagnostics and editor selection");
            } finally {foreach(var child in windows)desk.RemoveOwnedForm(child);}
        }
        static void CheckThemeFrames(Desk desk) {
            var button=desk.Board.ActionPart("Theme");
            var bounds=desk.Board.Bounds;
            var times=new long[12];
            for(int i=0;i<times.Length;i++) {
                bool previous=desk.Amber;
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                Click(button);
                times[i]=elapsed.ElapsedMilliseconds;
                if(desk.Amber==previous || desk.Board.TextPart("ThemeIcon").Text!=(desk.Amber?"\uE706":"\uE708"))
                    throw new Exception("Theme did not change");
                CheckRestoredFrame(desk);
                if(bounds!=desk.Board.Bounds)throw new Exception("Theme changed layout");
            }
            Array.Sort(times);
            Console.WriteLine("Theme switch incl. persistence, ms: "+String.Join(",",times));
            Check(true,"12 successive dashboard theme switches with full frame inspection");
        }
        static void CheckModalTheme(Desk desk,Settings cfg) {
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var item=(System.Windows.Forms.ToolStripMenuItem)typeof(Desk).GetField("themeMenu",flags).GetValue(desk);
            bool ok=false;
            using(var panel=new Options(cfg,desk.Amber)) {
                panel.Opacity=0;
                panel.ShowInTaskbar=false;
                panel.Shown+=delegate {
                    panel.BeginInvoke(new Action(delegate {
                        try {
                            bool before=desk.Amber;
                            item.PerformClick();
                            ok=panel.Visible && desk.Visible && panel.Amber!=before && panel.Amber==desk.Amber &&
                                desk.Board.TextPart("ThemeIcon").Text==(desk.Amber?"\uE706":"\uE708");
                            item.PerformClick();
                            ok=ok && panel.Amber==before && desk.Amber==before;
                        } finally {panel.Close();}
                    }));
                };
                typeof(Surface).GetMethod("ShowPanel",flags).Invoke(desk,new object[]{panel});
            }
            Check(ok,"modal settings tray switch and dashboard theme");
        }
        static void CheckLayout(Surface form,int dpi,string folder) {
            var controls=form.Controls.Cast<System.Windows.Forms.Control>().ToArray();
            var bounds=controls.Select(c=>c.Bounds).ToArray();
            for(int i=0;i<controls.Length;i++) {
                var a=controls[i];
                if(!form.ClientRectangle.Contains(a.Bounds))throw new Exception("Outside form "+dpi+" "+a.Text);
                var button=a as ActionButton;
                if(button!=null) {
                    int text=System.Windows.Forms.TextRenderer.MeasureText(a.Text,a.Font,System.Drawing.Size.Empty,
                        System.Windows.Forms.TextFormatFlags.SingleLine|System.Windows.Forms.TextFormatFlags.NoPadding).Width;
                    int icon=button.Symbol==Glyph.None?0:a.Height/2+a.Height/4;
                    if(text+icon+8*dpi/96>a.Width)throw new Exception("Button clipping "+dpi+" "+a.Text);
                }
                for(int j=0;j<i;j++){
                    var b=controls[j];
                    if(a.Bounds.IntersectsWith(b.Bounds))throw new Exception("Overlap "+dpi+" "+a.Text+a.Bounds+" / "+b.Text+b.Bounds);
                    if(a is ActionButton && b is ActionButton && a.Top<b.Bottom && b.Top<a.Bottom &&
                        Math.Max(a.Left-b.Right,b.Left-a.Right)<14*dpi/96)
                        throw new Exception("Button spacing "+a.Text+" / "+b.Text);
                }
            }
            form.ApplyLook(false);
            Check(bounds.SequenceEqual(controls.Select(c=>c.Bounds)),"light layout "+form.Text+" "+dpi);
            if(dpi==120 && form is Options) SaveView(form,folder,"light-settings");
            form.ApplyLook(true);
            Check(bounds.SequenceEqual(controls.Select(c=>c.Bounds)),"dark layout "+form.Text+" "+dpi);
        }
        static void CheckDashboardLayout(Desk desk,int dpi,string folder) {
            System.Windows.Forms.Application.DoEvents();
            foreach(bool dark in new[]{false,true}) {
                desk.ApplyLook(dark);
                CheckRestoredFrame(desk);
                var root=desk.Board.Root;
                foreach(var action in new[]{"Minimize","Close","Copy","Settings","Relay","Report","Power","Theme","Check","Speed"}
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
                    System.Windows.Forms.Application.DoEvents();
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
            if(form is Desk) {
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Frame((Desk)form)));
                using(var stream=File.Create(Path.Combine(folder,name+".png")))encoder.Save(stream);
                return;
            }
            using(var bmp=new System.Drawing.Bitmap(form.Width,form.Height)) {
                form.DrawToBitmap(bmp,form.ClientRectangle);
                bmp.Save(Path.Combine(folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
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
        static void Check(bool ok,string label) {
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
                    AgTests.Run(folder);
                    CheckSmart(cfg,e);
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
                    System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.ThrowException);
                    AppDomain.CurrentDomain.UnhandledException+=delegate(object sender,UnhandledExceptionEventArgs ev) {
                        var err=ev.ExceptionObject as System.ComponentModel.Win32Exception;
                        Console.WriteLine("Unhandled "+ev.ExceptionObject.GetType().Name+(err==null?"":" code="+err.NativeErrorCode+" message="+err.Message));
                        if(err!=null) Console.WriteLine(err.StackTrace);
                    };
                    System.Windows.Forms.Application.EnableVisualStyles();
                    System.Windows.Forms.Control.CheckForIllegalCrossThreadCalls=true;
                    Check(AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(),new IntPtr(-4)),"per monitor DPI v2 process");
                    var held=new TcpListener(IPAddress.Loopback,initial.Port);
                    held.ExclusiveAddressUse=true;
                    held.Start();
                    using(var d=new Desk(folder,false,desktopKey)) using(var opt=new Options(initial))
                    using(var report=new RouteDialog(null,new Settings{Ports=new[]{7891,7892,7893}},true))
                    using(var relay=new ProcessRelay(folder)) using(var processDialog=new ProcessDialog(relay,initial.Port,true)) {
                        using(var num=new ThemeNumber {Minimum=15,Maximum=3600,Value=99999})
                        using(var inp=new ThemeInput {Text="https://example.com/204"}) {
                            Check(num.Value==3600,"ThemeNumber clamps above max");
                            num.Value=1;
                            Check(num.Value==15,"ThemeNumber clamps below min");
                            Check(inp.Text=="https://example.com/204","ThemeInput text roundtrip");
                        }
                        foreach(var form in new System.Windows.Forms.Form[]{d,opt,processDialog,report}) {
                            form.ShowInTaskbar=false;
                            form.StartPosition=System.Windows.Forms.FormStartPosition.Manual;
                            form.Location=new System.Drawing.Point(-4000,-4000);
                            form.Opacity=0;
                            form.Show();
                        }
                        for(int i=0;i<20;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("等待释放端口"),"wait without taking over occupied port");
                        held.Stop();
                        for(int i=0;i<120;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("正在运行"),"desktop core startup");
                        Click(d.Board.ActionPart("Check"));
                        for(int i=0;i<35;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Diagnostic").Text.Contains("测试通过"),"entry test from dashboard");
                        for(int i=0;i<60 && !d.Board.TextPart("Status").Text.Contains("正在运行");i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Board.TextPart("Status").Text.Contains("正在运行"),"dashboard ready after test");
                        var original=File.ReadAllText(Path.Combine(folder,"settings.json"));
                        var entryField=processDialog.Controls.OfType<ThemeNumber>().Single();
                        var portInput=entryField.Controls.OfType<System.Windows.Forms.TextBox>().Single();
                        portInput.Text="";
                        Check(portInput.Text=="","relay port hints never commit incomplete edits");
                        portInput.Text=initial.Port.ToString();
                        Check(processDialog.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("是统一入口")),"process proxy highlights entry conflict");
                        entryField.Value=relay.Port;
                        Check(d.Amber && opt.Amber,"dark theme on both surfaces");
                        Check((string)d.Board.ActionPart("Relay").Content=="进程代理" &&
                              processDialog.Controls.OfType<ActionButton>().Single(bn=>bn.Text=="启动转发").Enabled==ProcessRelay.Available &&
                              !relay.Running,"process proxy manual start only");
                        Check(d.Text=="ProxyHub Desktop" && opt.Text.StartsWith(d.Text) &&
                            d.FormBorderStyle==System.Windows.Forms.FormBorderStyle.None && opt.FormBorderStyle==d.FormBorderStyle,"brand and integrated headers");
                        Check(d.Board.ActionPart("Minimize")!=null && d.Board.ActionPart("Close")!=null && opt.Controls.OfType<CaptionButton>().Single().CloseAction,"window actions");
                        Click(d.Board.ActionPart("Power"));
                        Check(new SystemProxy(folder,desktopKey).Owns(),"desktop takes over isolated proxy");
                        d.RenderAt(120);
                        Check(d.Controls.Count==1 && d.Controls[0]==d.Board,"one dashboard surface");
                        Click(d.Board.ActionPart("Theme"));
                        Check(!d.Amber && !Appearance.Read(folder),"persist light theme");
                        CheckSwitches(d);
                        SaveView(d,folder,"light");
                        Click(d.Board.ActionPart("Theme"));
                        Check(d.Amber && Appearance.Read(folder) && File.ReadAllText(Path.Combine(folder,"settings.json"))==original,"persist amber without network settings writes");
                        CheckSwitches(d);
                        CheckThemeFrames(d);
                        CheckThemeGroup(d,opt,processDialog,report);
                        CheckModalTheme(d,initial);
                        CheckDashboardRestore(d);
                        Probe(initial.Port,"probe.invalid");
                        Check((string)d.Board.Modes[0].Tag=="active","selected mode preserved");
                        var compact=d.FitDpi(144,new System.Drawing.Size(1366,728));
                        Check(compact<144 && compact*Dashboard.DesignHeight/96<728,"small screen fit");
                        foreach(int dpi in new[]{96,compact,120,144,168,192,120}) {
                            d.RenderAt(dpi);opt.RenderAt(dpi);
                            Check(d.ClientSize.Width==(Dashboard.DesignWidth*dpi+48)/96 && opt.ClientSize.Width==(Options.WindowWidth*dpi+48)/96,"DPI layout "+dpi);
                            CheckDashboardLayout(d,dpi,folder);
                            CheckLayout(opt,dpi,folder);
                            processDialog.RenderAt(dpi);
                            report.RenderAt(dpi);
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
                        CheckModes(d,folder);
                        CheckDashboardHistory(d,folder);
                        Console.WriteLine("rendered, closing windows");
                        opt.Controls.OfType<CaptionButton>().Single().PerformClick();
                        Check(!opt.Visible,"settings close");
                        Click(d.Board.ActionPart("Minimize"));
                        Check(d.WindowState==System.Windows.Forms.FormWindowState.Minimized,"minimize");
                        d.WindowState=System.Windows.Forms.FormWindowState.Normal;
                        Click(d.Board.ActionPart("Close"));
                        Check(!d.Visible && !d.IsDisposed,"close to tray");
                        Probe(initial.Port,"probe.invalid");
                        Check(true,"entry still routes from tray");
                        d.Show();
                        var speed=d.Board.ActionPart("Speed");
                        Click(speed);
                        Check(!speed.IsEnabled,"speed test started");
                        d.Quit();
                        Check(!d.IsDisposed,"exit waits for in-flight test");
                        for(int i=0;!d.IsDisposed && i<140;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.IsDisposed && Engine.PortAvailable(initial.Port),"desktop shutdown after entry test");
                    }
                    Check(!new SystemProxy(folder,desktopKey).Owns(),"desktop restores isolated proxy");
                }
                return 0;
            } catch(Exception ex) { Console.WriteLine(ex.GetType().Name+" "+ex.Message); Console.WriteLine(ex.StackTrace); return 1; }
            finally {registry.DeleteSubKey(desktopKey,false);}
        }
    }
}
