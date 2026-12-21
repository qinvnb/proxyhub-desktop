using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DrawingIcon=System.Drawing.Icon;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyTitle("ProxyHub Desktop")]
[assembly: System.Reflection.AssemblyProduct("ProxyHub Desktop")]
[assembly: System.Reflection.AssemblyDescription("ProxyHub Desktop")]

namespace ProxyHub {
    internal static class Brand {
        public const string Name="ProxyHub Desktop";
    }

    sealed class Appearance {
        public bool Amber=true;
        internal static bool Read(string folder) {
            string path=Path.Combine(folder,"appearance.json");
            try {return !File.Exists(path) || Settings.Decode<Appearance>(File.ReadAllText(path)).Amber;}
            catch(Exception){return true;}
        }
    }

    abstract class Surface : Window {
        internal static Application CreateApplication() {
            var app=new Application {ShutdownMode=ShutdownMode.OnMainWindowClose};
            using(var stream=typeof(Surface).Assembly.GetManifestResourceStream("styles.xaml"))
                app.Resources=(ResourceDictionary)XamlReader.Load(stream);
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(app.Dispatcher));
            return app;
        }

        static readonly DrawingIcon DarkIcon=DrawingIcon.ExtractAssociatedIcon(typeof(Surface).Assembly.Location);
        static readonly DrawingIcon LightIcon=LoadLightIcon();
        static DrawingIcon LoadLightIcon() {
            using(var data=typeof(Surface).Assembly.GetManifestResourceStream("light.ico"))
            using(var image=new DrawingIcon(data,32,32))return (DrawingIcon)image.Clone();
        }
        protected DrawingIcon TrayIcon {get{return Amber?DarkIcon:LightIcon;}}
        internal bool Amber {get;private set;}
        internal bool IsClosed {get;private set;}
        internal readonly Size Design;
        internal FrameworkElement View {get{return ((Viewbox)Content).Child as FrameworkElement;}}
        protected Surface(string title,int width,int height) {
            Title=title;
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.CanMinimize;
            WindowStartupLocation=WindowStartupLocation.CenterScreen;
            FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");
            FontSize=13;
            Language=XmlLanguage.GetLanguage("zh-CN");
            SetResourceReference(BackgroundProperty,"Base");
            SetResourceReference(ForegroundProperty,"Ink");
            Design=new Size(width,height);
            Fit(SystemParameters.WorkArea.Size);
            Closed+=delegate {IsClosed=true;};
        }
        protected void Mount(FrameworkElement view) {
            view.Width=Design.Width;view.Height=Design.Height;
            Content=new Viewbox {Child=view};
        }
        protected bool ShowPanel(Surface panel) {
            panel.Owner=this;
            return panel.ShowDialog()==true;
        }
        protected void MoveFromHeader(bool menu) {
            if(menu) {
                var position=PointToScreen(Mouse.GetPosition(this));
                var scale=PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
                SystemCommands.ShowSystemMenu(this,scale.Transform(position));
            }
            else if(Mouse.LeftButton==MouseButtonState.Pressed)DragMove();
        }
        internal void ApplyLook(bool amber) {
            if(IsClosed)return;
            Amber=amber;
            var theme=(amber?ThemePalette.Night:ThemePalette.Day).Resources();
            var layers=Resources.MergedDictionaries;
            if(layers.Count==0)layers.Add(theme);else layers[0]=theme;
            Icon=Imaging.CreateBitmapSourceFromHIcon(TrayIcon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            RefreshThemeActions();
            foreach(Window child in OwnedWindows) {
                var panel=child as Surface;
                if(panel!=null)panel.ApplyLook(amber);
            }
        }
        protected virtual void RefreshThemeActions() {}
        protected void Warn(string message) {
#if PROXYHUB_TESTS
            throw new InvalidOperationException(message);
#else
            MessageBox.Show(this,message,Brand.Name,MessageBoxButton.OK,MessageBoxImage.Warning);
#endif
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo {public int Size;public RECT Bounds,Work;public int Flags;}
        [StructLayout(LayoutKind.Sequential)]
        struct RECT {public int Left,Top,Right,Bottom;}
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window,int flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr handle,int attribute,ref int value,int size);
        internal void Fit(Size work) {
            double scale=Math.Min(1,Math.Min((work.Width-16)/Design.Width,(work.Height-16)/Design.Height));
            Width=Design.Width*scale;Height=Design.Height*scale;
        }
        void FitMonitor() {
            var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
            if(IsClosed)return;
            var handle=new WindowInteropHelper(this).Handle;
            if(handle==IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(handle,2),ref info))return;
            // A tray-only startup has an HWND before WPF attaches the visual tree.
            var source=HwndSource.FromHwnd(handle);
            if(source==null || source.CompositionTarget==null)return;
            var scale=source.CompositionTarget.TransformFromDevice;
            Fit(new Size((info.Work.Right-info.Work.Left)*scale.M11,(info.Work.Bottom-info.Work.Top)*scale.M22));
        }
        protected override void OnSourceInitialized(EventArgs e) {
            base.OnSourceInitialized(e);
            var hwnd=new WindowInteropHelper(this).Handle;
            int rounded=2;
            DwmSetWindowAttribute(hwnd,33,ref rounded,4);
            FitMonitor();
            HwndSource.FromHwnd(hwnd).AddHook(WindowMessage);
        }
        protected virtual IntPtr WindowMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
            if(msg==0x02E0 || msg==0x007E || msg==0x001A)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(FitMonitor));
            return IntPtr.Zero;
        }
    }
}
