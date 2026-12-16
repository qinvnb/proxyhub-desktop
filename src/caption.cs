using System;
using System.Drawing;
using System.Drawing.Drawing2D;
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
        bool hover, pressed;
        public CaptionButton(bool close) {
            CloseAction=close;
            AccessibleName=close?"关闭":"最小化";
            Font=new Font(Surface.IconFontName,9f);
            Text=close?"\uE8BB":"\uE921";
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            DoubleBuffered=true;
            Cursor=Cursors.Hand;
            if(close)FlatAppearance.MouseOverBackColor=Color.FromArgb(220,53,69);
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){hover=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){pressed=e.Button==MouseButtons.Left;base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false;base.OnMouseUp(e);Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){pressed=false;base.OnMouseCaptureChanged(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(BackColor);
            var form=FindForm() as Surface;
            bool amber=form==null || form.Amber;
            Color fill=BackColor;
            if(hover || pressed) {
                if(CloseAction) fill=pressed?Color.FromArgb(192,38,52):Color.FromArgb(220,53,69);
                else fill=amber?(pressed?Color.FromArgb(48,56,74):Color.FromArgb(36,43,58)):
                    (pressed?Color.FromArgb(215,224,236):Color.FromArgb(230,236,245));
            }
            if(hover || pressed) {
                var r=new Rectangle(3,3,Width-6,Height-6);
                ActionButton.Panel(g,r,Math.Max(4,Height/5),fill,fill);
            }
            Color fg=(CloseAction && (hover || pressed))?Color.White:ForeColor;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float cx=Width/2f, cy=Height/2f;
            float half=Math.Max(4f,Height*0.145f);
            using(var pen=new Pen(fg,Math.Max(1.35f,Height/22f))) {
                pen.StartCap=LineCap.Round;
                pen.EndCap=LineCap.Round;
                if(CloseAction) {
                    g.DrawLine(pen,cx-half,cy-half,cx+half,cy+half);
                    g.DrawLine(pen,cx+half,cy-half,cx-half,cy+half);
                } else {
                    g.DrawLine(pen,cx-half,cy,cx+half,cy);
                }
            }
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
                const int SysMenu=0x80000, MinBox=0x20000, DropShadow=0x20000;
                // Buffer the dashboard and its native child windows as one frame.
                // Leave the settings editor's native text fields uncomposited.
                const int WS_EX_COMPOSITED=0x02000000;
                if(this is Desk)p.ExStyle|=WS_EX_COMPOSITED;
                p.Style|=SysMenu;
                if(MinimizeBox)p.Style|=MinBox;
                p.ClassStyle|=DropShadow;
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
