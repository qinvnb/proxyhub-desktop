using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ProxyHub {
    // Native Windows icon font. Keep glyphs in one place for both themes and all DPIs.
    enum Glyph {
        None=0, Gear=0xE713, Copy=0xE8C8, Theme=0xE706, Lock=0xE72E, Launch=0xE8A7,
        Pulse=0xE9D9, Speed=0xEC4A, Power=0xE7E8, Clear=0xE74D,
        Route=0xE8AB, Fast=0xE945, Backup=0xE895, Balance=0xE9E9
    }

    // Shared 60fps animation driver that stops automatically when idle (0% CPU when quiet).
    static class UiAnimator {
        static readonly Timer timer = new Timer { Interval = 16 };
        static readonly List<Func<bool>> active = new List<Func<bool>>();
        static UiAnimator() {
            timer.Tick += delegate {
                for (int i = active.Count - 1; i >= 0; i--) {
                    bool keep = false;
                    try { keep = active[i](); } catch { keep = false; }
                    if (!keep) active.RemoveAt(i);
                }
                if (active.Count == 0) timer.Stop();
            };
        }
        public static void Run(Func<bool> step) {
            if (!active.Contains(step)) active.Add(step);
            if (!timer.Enabled) timer.Start();
        }
        public static Color Blend(Color a, Color b, float t) {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }

    // Keep native button input, keyboard and accessibility. Paint the entire face in
    // one pass, including the corners, even on a partial invalidate at fractional DPI.
    sealed class ActionButton : Button {
        internal Color Surround,DisabledText;
        internal Glyph Symbol;
        internal bool Accent;
        internal bool Navigation;
        bool hover,pressed;
        float hoverT;
        readonly Func<bool> animStep;
        public ActionButton() {
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
            animStep=TickHover;
        }
        bool TickHover() {
            if (IsDisposed || Disposing) return false;
            float target = hover ? 1f : 0f;
            float delta = target - hoverT;
            if (Math.Abs(delta) < 0.04f) {
                hoverT = target;
                Invalidate();
                return false;
            }
            hoverT += delta * 0.34f;
            Invalidate();
            return true;
        }
        internal static GraphicsPath RoundedRect(Rectangle rect, int radius) {
            int r = Math.Max(1, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2));
            int d = r * 2;
            var path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d - 1, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d - 1, rect.Bottom - d - 1, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d - 1, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
        internal static void Panel(Graphics g, Rectangle rect, int radius, Color fill, Color border) {
            using(var path=RoundedRect(rect, radius)) using(var brush=new SolidBrush(fill)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillPath(brush,path);
                if (border.A > 0) {
                    using(var pen=new Pen(border))g.DrawPath(pen,path);
                }
            }
        }
        void AnimateHover() {
            if (!IsHandleCreated || !Visible) { hoverT = hover ? 1f : 0f; Invalidate(); return; }
            UiAnimator.Run(animStep);
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;base.OnMouseEnter(e);AnimateHover();}
        protected override void OnMouseLeave(EventArgs e){hover=false;base.OnMouseLeave(e);AnimateHover();}
        protected override void OnMouseDown(MouseEventArgs e){pressed=e.Button==MouseButtons.Left;base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false;base.OnMouseUp(e);Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){pressed=false;base.OnMouseCaptureChanged(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(Surround);
            var fg=Enabled?ForeColor:DisabledText;
            bool quiet=Navigation || Symbol==Glyph.Lock || Symbol==Glyph.Launch;
            bool selected=Navigation && Accent;
            Color idle=quiet && !Accent?Surround:BackColor;
            if(selected) {
                idle=UiAnimator.Blend(Surround,BackColor,0.13f);
                fg=BackColor;
            }
            Color bg=selected?UiAnimator.Blend(idle,BackColor,pressed?0.14f:hoverT*0.06f):
                !Enabled?Surround:pressed?FlatAppearance.MouseDownBackColor:
                UiAnimator.Blend(idle,FlatAppearance.MouseOverBackColor,hoverT);
            if(!quiet || Accent || hoverT>0.01f) {
                var border=quiet || Accent?bg:FlatAppearance.BorderColor;
                Panel(g,ClientRectangle,Math.Max(4,Height/6),bg,border);
            }
            if(selected) {
                int w=Math.Max(2,Height/14);
                Panel(g,new Rectangle(0,Height/4,w,Height/2),w/2,fg,Color.Transparent);
            }
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            int size=Symbol==Glyph.None?0:Height/2, gap=size/2;
            int left=Navigation?Height*2/5:(Width-TextRenderer.MeasureText(g,Text,Font,Size.Empty,flags).Width-size-gap)/2;
            var form = FindForm() as Surface;
            if(size>0 && form!=null) {
                var icons=form.Icons;
                var centered=flags|TextFormatFlags.HorizontalCenter;
                TextRenderer.DrawText(g,((char)Symbol).ToString(),icons,new Rectangle(left-2,0,size+4,Height),fg,centered);
            }
            int start=left+size+gap;
            TextRenderer.DrawText(g,Text,Font,new Rectangle(start,0,Width-start,Height),fg,flags);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4),fg,bg);
        }
    }
}
