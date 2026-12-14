using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProxyHub {
    partial class Surface {
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
        [StructLayout(LayoutKind.Sequential)]
        struct WindowRect { public int Left,Top,Right,Bottom; }

        readonly Size designSize;
        readonly Dictionary<Control,Rectangle> layout=new Dictionary<Control,Rectangle>();
        readonly Dictionary<Control,Font> designFonts=new Dictionary<Control,Font>();
        readonly List<Font> scaledFonts=new List<Font>();
        int dpi=96;
        bool initialized,scaling;
        int Px(int value) {return (value*dpi+48)/96;}
        Rectangle Pixels(Rectangle r) {
            return Rectangle.FromLTRB(Px(r.Left),Px(r.Top),Px(r.Right),Px(r.Bottom));
        }

        // Always start from logical coordinates, including after switching back to a previous screen.
        internal void RenderAt(int newDpi) {
            if (scaling || newDpi<=0 || (initialized && newDpi==dpi)) return;
            scaling=true;
            SuspendLayout();
            try {
                if(!initialized) {
                    foreach(var c in layout.Keys) designFonts[c]=c.Font;
                    initialized=true;
                }
                dpi=newDpi;
                var old=scaledFonts.ToArray();
                scaledFonts.Clear();
                var fonts=new Dictionary<Font,Font>();
                ClientSize=new Size(Px(designSize.Width),Px(designSize.Height));
                foreach(var pair in layout) {
                    var c=pair.Key;
                    var original=designFonts[c];
                    Font font;
                    if(!fonts.TryGetValue(original,out font)) {
                        float pixels=original.SizeInPoints*dpi/72f;
                        font=new Font(original.FontFamily,pixels,original.Style,GraphicsUnit.Pixel);
                        scaledFonts.Add(font);
                        fonts[original]=font;
                    }
                    c.Font=font;
                    c.Bounds=Pixels(pair.Value);
                }
                foreach(var font in old) font.Dispose();
            } finally {
                ResumeLayout(true);scaling=false;
                Invalidate(true);
            }
        }
        internal int FitDpi(int requested, Size area) {
            int fit=Math.Min((area.Width-16)*96/designSize.Width,(area.Height-16)*96/designSize.Height);
            return Math.Min(requested,Math.Max(1,fit));
        }
        protected override void OnLoad(EventArgs e) {
            int current=(int)GetDpiForWindow(Handle);
            RenderAt(FitDpi(current,Screen.FromHandle(Handle).WorkingArea.Size));
            StyleWindow();
            if(StartPosition==FormStartPosition.CenterParent && Owner!=null) CenterToParent();
            else if(StartPosition==FormStartPosition.CenterScreen) CenterToScreen();
            base.OnLoad(e);
        }
        protected override void WndProc(ref Message m) {
            if(CaptionMessage(ref m))return;
            const int DpiChanged=0x02E0;
            if(m.Msg==DpiChanged && initialized && !scaling) {
                var rect=(WindowRect)Marshal.PtrToStructure(m.LParam,typeof(WindowRect));
                int next=(int)(m.WParam.ToInt64() & 65535);
                var target=Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom);
                var work=Screen.FromRectangle(target).WorkingArea;
                RenderAt(FitDpi(next,work.Size));
                Location=new Point(Math.Max(work.Left,Math.Min(rect.Left,work.Right-Width)),
                    Math.Max(work.Top,Math.Min(rect.Top,work.Bottom-Height)));
                m.Result=IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
        protected override void Dispose(bool disposing) {
            base.Dispose(disposing);
            if(disposing) {
                foreach(var font in scaledFonts) font.Dispose();
                scaledFonts.Clear();
            }
        }
    }
}
