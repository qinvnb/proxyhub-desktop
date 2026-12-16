using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Linq;

namespace ProxyHub {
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
                                if (first.Contains("probe.invalid")) Interlocked.Increment(ref Hits);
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
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern int GetPixel(IntPtr dc,int x,int y);
        // Refresh real child windows in the order that used to leave stale button
        // pixels. DrawToBitmap alone starts with a clean surface and misses this.
        static void CheckSwitches(Desk desk) {
            var buttons=desk.Controls.OfType<ActionButton>();
            var switches=desk.Controls.OfType<ThemeCheck>().ToArray();
            Check(switches.Length==2,"both switches present");
            foreach(var toggle in switches) {
                var button=toggle.Text=="直连优先"?buttons.Single(b=>b.Symbol==Glyph.Power):buttons.First(b=>b.Text=="锁定");
                bool original=toggle.Checked;
                for(int i=0;i<2;i++) {
                    toggle.Checked=!toggle.Checked;
                    button.Refresh();
                    toggle.Refresh();
                    using(var g=toggle.CreateGraphics()) {
                        var dc=g.GetHdc();
                        try {
                            int expected=System.Drawing.ColorTranslator.ToWin32(toggle.BackColor);
                            for(int x=1;x<toggle.Width-1;x+=5)
                                if(GetPixel(dc,x,1)!=expected)
                                    throw new Exception("Stale WM_PAINT pixels on "+toggle.Text);
                        } finally {g.ReleaseHdc(dc);}
                    }
                }
                Check(toggle.Checked==original,"clean WM_PAINT "+toggle.Text);
            }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetUpdateRect(IntPtr window, IntPtr rect, bool erase);
        static void CheckThemeFrames(Desk desk) {
            var button=desk.Controls.OfType<ActionButton>().Single(b=>b.Symbol==Glyph.Theme);
            var controls=desk.Controls.Cast<System.Windows.Forms.Control>().Where(c=>c.Visible).ToArray();
            var bounds=controls.Select(c=>c.Bounds).ToArray();
            var times=new long[12];
            for(int i=0;i<times.Length;i++) {
                bool previous=desk.Amber;
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                button.PerformClick();
                times[i]=elapsed.ElapsedMilliseconds;
                // No message pump or DrawToBitmap before this check. A deferred
                // child paint could otherwise leave the old theme on screen.
                if(desk.Amber==previous || button.Text!=(desk.Amber?"浅色":"深色"))
                    throw new Exception("Theme did not change");
                foreach(var c in controls)
                    if(GetUpdateRect(c.Handle,IntPtr.Zero,false))
                        throw new Exception("Deferred theme paint: "+c.GetType().Name+" "+c.Text);
                if(!bounds.SequenceEqual(controls.Select(c=>c.Bounds)))
                    throw new Exception("Theme changed layout");
            }
            Array.Sort(times);
            Console.WriteLine("Theme switch incl. persistence, ms: "+String.Join(",",times));
            Check(true,"12 consecutive theme switches with all dashboard children painted");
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
            if(form is Desk && (dpi==96 || dpi==192))SaveView(form,folder,"main-"+dpi);
        }
        static void SaveView(Surface form,string folder,string name) {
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
            var root=Microsoft.Win32.Registry.CurrentUser;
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
            var registry=Microsoft.Win32.Registry.CurrentUser;
            try {
                registry.CreateSubKey(desktopKey).Dispose();
                CheckFastPaths();
                using(var a=new Stub()) using(var b=new Stub()) using(var c=new Stub()) using(var e=new Engine()) {
                    var cfg=new Settings {Ports=new[]{a.Port,b.Port,c.Port}, Protocols=new[]{"http","http","http"},
                        TestUrl="http://test.invalid/ok",Rules="probe.invalid Clash",Port=25741};
                    string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"core");
                    e.Start(folder,cfg);
                    CheckSmart(cfg,e);
                    e.Test(cfg);
                    Thread.Sleep(350);
                    var state=e.Read();
                    Check(e.CheckEntry(cfg)==204,"actual gateway test");
                    Thread.Sleep(300);
                    var after=e.Read();
                    Check(after.Up>state.Up && after.Down>state.Down,"entry test counts bytes in both directions");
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
                    e.Dispose();
                    initial.Port=25742;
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
                    using(var d=new Desk(folder,false,desktopKey)) using(var opt=new Options(initial)) {
                        using(var num=new ThemeNumber {Minimum=15,Maximum=3600,Value=99999})
                        using(var inp=new ThemeInput {Text="https://example.com/204"}) {
                            Check(num.Value==3600,"ThemeNumber clamps above max");
                            num.Value=1;
                            Check(num.Value==15,"ThemeNumber clamps below min");
                            Check(inp.Text=="https://example.com/204","ThemeInput text roundtrip");
                        }
                        foreach(var form in new System.Windows.Forms.Form[]{d,opt}) {
                            form.ShowInTaskbar=false;
                            form.StartPosition=System.Windows.Forms.FormStartPosition.Manual;
                            form.Location=new System.Drawing.Point(-4000,-4000);
                            form.Opacity=0;
                            form.Show();
                        }
                        for(int i=0;i<20;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("等待释放端口")),"wait without taking over occupied port");
                        held.Stop();
                        for(int i=0;i<120;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("正在运行")),"desktop core startup");
                        d.Controls.OfType<System.Windows.Forms.Button>().First(bn=>bn.Text=="测试入口").PerformClick();
                        for(int i=0;i<35;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("测试通过")),"entry test from dashboard");
                        for(int i=0;i<60 && !d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("正在运行"));i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(50);}
                        Check(d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Text.Contains("正在运行")),"dashboard ready after test");
                        var original=File.ReadAllText(Path.Combine(folder,"settings.json"));
                        Check(d.Amber && opt.Amber,"dark theme on both surfaces");
                        Check(d.Text=="ProxyHub Desktop" && opt.Text.StartsWith(d.Text) &&
                            d.FormBorderStyle==System.Windows.Forms.FormBorderStyle.None && opt.FormBorderStyle==d.FormBorderStyle,"brand and integrated headers");
                        Check(d.Controls.OfType<CaptionButton>().Count()==2 && opt.Controls.OfType<CaptionButton>().Single().CloseAction,"window actions");
                        var takeover=d.Controls.OfType<ActionButton>().Single(btn=>btn.Symbol==Glyph.Power);
                        takeover.PerformClick();
                        Check(new SystemProxy(folder,desktopKey).Owns(),"desktop takes over isolated proxy");
                        d.RenderAt(120);
                        Check(d.Controls.OfType<ActionButton>().Single(btn=>btn.Text=="设置").BackColor==Surface.Orange,"accent settings");
                        d.Controls.OfType<System.Windows.Forms.Button>().First(bn=>bn.Text=="浅色").PerformClick();
                        Check(!d.Amber && !Appearance.Read(folder),"persist light theme");
                        CheckSwitches(d);
                        SaveView(d,folder,"light");
                        d.Controls.OfType<System.Windows.Forms.Button>().First(bn=>bn.Text=="深色").PerformClick();
                        Check(d.Amber && Appearance.Read(folder) && File.ReadAllText(Path.Combine(folder,"settings.json"))==original,"persist amber without network settings writes");
                        CheckSwitches(d);
                        CheckThemeFrames(d);
                        Probe(initial.Port,"probe.invalid");
                        Check(d.Controls.OfType<System.Windows.Forms.Button>().First(bn=>bn.Text=="智能分流").BackColor==Surface.Orange,"selected mode preserved");
                        var compact=d.FitDpi(144,new System.Drawing.Size(1366,728));
                        Check(compact<144 && compact*676/96<728,"small screen fit");
                        foreach(int dpi in new[]{96,compact,120,144,168,192,120}) {
                            d.RenderAt(dpi);opt.RenderAt(dpi);
                            Check(d.ClientSize.Width==(960*dpi+48)/96 && opt.ClientSize.Width==(816*dpi+48)/96,"DPI layout "+dpi);
                            CheckLayout(d,dpi,folder);
                            CheckLayout(opt,dpi,folder);
                            var copy=d.Controls.OfType<System.Windows.Forms.Button>().First(bn=>bn.Text=="复制入口");
                            Check(!d.Controls.OfType<System.Windows.Forms.Label>().Any(l=>l.Bounds.IntersectsWith(copy.Bounds)),"header button clear");
                            Check(d.DragArea(new System.Drawing.Point(12,8)) && !d.DragArea(copy.Location)
                                && d.Controls.OfType<CaptionButton>().All(btn=>!d.DragArea(btn.Location) && btn.BackColor==Surface.Header),
                                "draggable header with separate action hit areas");
                        }
                        SaveView(d,folder,"main");
                        SaveView(opt,folder,"settings");
                        Console.WriteLine("rendered, closing windows");
                        opt.Controls.OfType<CaptionButton>().Single().PerformClick();
                        Check(!opt.Visible,"settings close");
                        d.Controls.OfType<CaptionButton>().First(btn=>!btn.CloseAction).PerformClick();
                        Check(d.WindowState==System.Windows.Forms.FormWindowState.Minimized,"minimize");
                        d.WindowState=System.Windows.Forms.FormWindowState.Normal;
                        d.Controls.OfType<CaptionButton>().First(btn=>btn.CloseAction).PerformClick();
                        Check(!d.Visible && !d.IsDisposed,"close to tray");
                        Probe(initial.Port,"probe.invalid");
                        Check(true,"entry still routes from tray");
                        d.Show();
                        var speed=d.Controls.OfType<ActionButton>().Single(btn=>btn.Symbol==Glyph.Speed);
                        speed.PerformClick();
                        Check(!speed.Enabled,"speed test started");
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
