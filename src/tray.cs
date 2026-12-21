using System;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace ProxyHub {
    // Shell owns the notification icon. Both the popup and its items use the dashboard templates.
    sealed class Tray {
        const int Callback=0x8001, Add=0, Modify=1, Delete=2;
        static readonly int TaskbarCreated=RegisterWindowMessage("TaskbarCreated");
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct IconData {
            public int Size;
            public IntPtr Window;
            public int Id,Flags,Message;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
            public int State,StateMask;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
            public int Timeout;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Title;
            public int InfoFlags;
            public Guid Guid;
            public IntPtr BalloonIcon;
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(int action,ref IconData data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        readonly ContextMenu menu=new ContextMenu {Placement=PlacementMode.MousePoint,MinWidth=196};
        readonly Action reveal;
        IconData data=new IconData {Size=Marshal.SizeOf(typeof(IconData)),Id=1,Message=Callback,Tip=Brand.Name};
        internal Tray(Desk desk,Action reveal) {
            this.reveal=reveal;
            menu.Template=(ControlTemplate)desk.FindResource("ChoiceMenu");
            desk.SourceInitialized+=delegate {
                data.Window=new WindowInteropHelper(desk).Handle;
                HwndSource.FromHwnd(data.Window).AddHook(Handle);
#if !PROXYHUB_TESTS
                Publish(Add);
#endif
            };
            desk.Closed+=delegate {
                menu.IsOpen=false;
                Shell_NotifyIcon(Delete,ref data);
                data.Window=IntPtr.Zero;
            };
        }
        internal MenuItem Item(string title,Action click) {
            var item=new MenuItem {Header=title,Template=(ControlTemplate)menu.FindResource("Choice")};
            item.Click+=delegate {click();};
            menu.Items.Add(item);
            return item;
        }
        internal void Theme(Surface desk,IntPtr icon) {
            menu.Resources.MergedDictionaries.Clear();
            menu.Resources.MergedDictionaries.Add(desk.Resources.MergedDictionaries[0]);
            data.Icon=icon;
#if !PROXYHUB_TESTS
            if(data.Window!=IntPtr.Zero)Publish(Modify);
#endif
        }
        void Publish(int action) {
            data.Flags=1|2|4;
            Shell_NotifyIcon(action,ref data);
        }
        internal void Warning(string title,string message) {
            data.Flags=16;
            data.Info=message.Length>255?message.Substring(0,255):message;
            data.Title=title;data.InfoFlags=2;data.Timeout=5000;
            Shell_NotifyIcon(Modify,ref data);
        }
        IntPtr Handle(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
#if !PROXYHUB_TESTS
            if(msg==TaskbarCreated)Publish(Add);
#endif
            if(msg==Callback) {
                handled=true;
                if((int)l==0x203)reveal();
                if((int)l==0x205) {
                    SetForegroundWindow(hwnd);
                    menu.IsOpen=true;
                }
            }
            return IntPtr.Zero;
        }
    }
}
