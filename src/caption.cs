using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("ProxyHub Desktop")]
[assembly: System.Reflection.AssemblyProduct("ProxyHub Desktop")]
[assembly: System.Reflection.AssemblyDescription("ProxyHub Desktop")]

namespace ProxyHub {
    internal static class Brand {
        public const string Name="ProxyHub Desktop";
    }

    // Ordinary WinForms buttons retain keyboard interaction and accessibility while
    // the caption and the rest of the header share one theme and one pixel grid.
    sealed class CaptionButton : Button {
        internal readonly bool CloseAction;
        bool hovered;
        public CaptionButton(bool close) {
            CloseAction=close;
            AccessibleName=close?"关闭":"最小化";
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            DoubleBuffered=true;
        }
        protected override void OnMouseEnter(EventArgs e){hovered=true;Invalidate();base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hovered=false;Invalidate();base.OnMouseLeave(e);}
        protected override void OnPaint(PaintEventArgs e) {
            Color fill=BackColor;
            if(hovered) fill=CloseAction?Color.FromArgb(196,43,28):ControlPaint.Light(BackColor,.16f);
            e.Graphics.Clear(fill);
            int x=Width/2,y=Height/2,r=Math.Max(4,Height/6);
            using(var p=new Pen(hovered && CloseAction?Color.White:ForeColor,Math.Max(1,Height/22f))) {
                if(CloseAction) {
                    e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    e.Graphics.DrawLine(p,x-r,y-r,x+r,y+r);
                    e.Graphics.DrawLine(p,x+r,y-r,x-r,y+r);
                } else e.Graphics.DrawLine(p,x-r,y,x+r,y);
            }
            if(Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-3,-3),ForeColor,fill);
        }
    }

    partial class Surface {
        const int CaptionHit=2, HitTest=0x84, NcLeftDown=0xa1, NcRightUp=0xa5;
        int dragHeight;
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp);

        // Keep the native system menu and taskbar minimization without a second title strip.
        protected override CreateParams CreateParams {
            get {
                var p=base.CreateParams;
                const int SysMenu=0x80000, MinBox=0x20000;
                p.Style|=SysMenu;
                if(MinimizeBox)p.Style|=MinBox;
                return p;
            }
        }
        protected void InstallCaption(int height) {
            dragHeight=height;
            int right=designSize.Width;
            if(MinimizeBox) {
                var min=Add(new CaptionButton(false),right-94,2,46,32);
                min.Click+=delegate {WindowState=FormWindowState.Minimized;};
            }
            var close=Add(new CaptionButton(true),right-48,2,46,32);
            close.AccessibleName=MinimizeBox?"关闭到托盘":"关闭";
            close.Click+=delegate {Close();};
            foreach(var item in layout) {
                Control c=item.Key;
                if(item.Value.Bottom>height || !(c is Label || c is Wordmark))continue;
                c.MouseDown+=delegate(object sender,MouseEventArgs ev) {
                    if(ev.Button!=MouseButtons.Left)return;
                    Point pt=((Control)sender).PointToScreen(ev.Location);
                    ReleaseCapture();
                    SendMessage(Handle,NcLeftDown,(IntPtr)CaptionHit,PackPoint(pt));
                };
                c.MouseUp+=delegate(object sender,MouseEventArgs ev) {
                    if(ev.Button==MouseButtons.Right)
                        SendMessage(Handle,NcRightUp,(IntPtr)CaptionHit,PackPoint(((Control)sender).PointToScreen(ev.Location)));
                };
            }
        }
        static IntPtr PackPoint(Point pt) {return (IntPtr)((pt.X&65535)|(pt.Y<<16));}
        internal bool DragArea(Point p) {
            if(p.Y<0 || p.Y>=Px(dragHeight) || p.X<0 || p.X>=ClientSize.Width)return false;
            foreach(var pair in layout)
                if(pair.Key is Button && pair.Key.Bounds.Contains(p))return false;
            return true;
        }
        bool CaptionMessage(ref Message m) {
            if(m.Msg!=HitTest || dragHeight==0)return false;
            long coords=m.LParam.ToInt64();
            var screen=new Point(unchecked((short)coords),unchecked((short)(coords>>16)));
            if(!DragArea(PointToClient(screen)))return false;
            m.Result=(IntPtr)CaptionHit;
            return true;
        }
    }
}
