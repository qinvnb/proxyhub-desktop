using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ProxyHub {
    enum Glyph { None, Gear, Copy, Theme, Lock, Launch, Pulse, Speed, Power, Clear, Route, Fast, Backup, Balance }

    // Keep native button input, keyboard and accessibility. Paint the entire face in
    // one pass, including the corners, even on a partial invalidate at fractional DPI.
    sealed class ActionButton : Button {
        internal Color Surround,DisabledText;
        internal Glyph Symbol;
        internal bool Accent;
        bool hover,pressed;
        public ActionButton() {
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            UseVisualStyleBackColor=false;
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
        }
        internal static void Panel(Graphics g, Rectangle rect, int radius, Color fill, Color border) {
            int d=radius*2;
            using(var path=new GraphicsPath()) using(var brush=new SolidBrush(fill)) {
                path.AddArc(rect.Left,rect.Top,d,d,180,90);
                path.AddArc(rect.Right-d-1,rect.Top,d,d,270,90);
                path.AddArc(rect.Right-d-1,rect.Bottom-d-1,d,d,0,90);
                path.AddArc(rect.Left,rect.Bottom-d-1,d,d,90,90);
                path.CloseFigure();
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillPath(brush,path);
                using(var pen=new Pen(border))g.DrawPath(pen,path);
            }
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){hover=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){pressed=e.Button==MouseButtons.Left;base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){pressed=false;base.OnMouseCaptureChanged(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(Surround);
            var fg=Enabled?ForeColor:DisabledText;
            var bg=!Enabled?Surround:!hover?BackColor:pressed?FlatAppearance.MouseDownBackColor:FlatAppearance.MouseOverBackColor;
            Panel(g,ClientRectangle,Math.Max(3,Height/5),bg,hover && Enabled && !Accent?ForeColor:FlatAppearance.BorderColor);
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            int text=TextRenderer.MeasureText(g,Text,Font,Size.Empty,flags).Width;
            int size=Symbol==Glyph.None?0:Height/2;
            int gap=size/2;
            int left=(Width-text-size-gap)/2;
            if(size>0) {
                var state=g.Save();
                g.TranslateTransform(left,(Height-size)/2);
                g.ScaleTransform(size/20f,size/20f);
                using(var p=new Pen(fg,1.7f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
                    DrawSymbol(g,p);
                g.Restore(state);
            }
            int start=left+size+gap;
            TextRenderer.DrawText(g,Text,Font,new Rectangle(start,0,Width-start,Height),fg,flags);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4),fg,bg);
        }
        void DrawSymbol(Graphics g,Pen p) {
            switch(Symbol) {
                case Glyph.Gear:
                    var teeth=new PointF[32];
                    for(int i=0;i<32;i++){
                        double a=Math.PI*(i-.5)/16,r=i%4<2?9.2:7;
                        teeth[i]=new PointF(10+(float)(r*Math.Cos(a)),10+(float)(r*Math.Sin(a)));
                    }
                    g.DrawPolygon(p,teeth);g.DrawEllipse(p,6.6f,6.6f,6.8f,6.8f);break;
                case Glyph.Copy:
                    g.DrawRectangle(p,7,7,10,11);g.DrawLines(p,new[]{new Point(4,13),new Point(2,13),new Point(2,2),new Point(12,2),new Point(12,4)});break;
                case Glyph.Theme:
                    g.DrawEllipse(p,2,2,16,16);
                    using(var b=new SolidBrush(p.Color))g.FillPie(b,2,2,16,16,90,180);break;
                case Glyph.Lock:
                    g.DrawRectangle(p,4,9,12,9);g.DrawArc(p,6,2,8,10,180,180);
                    g.DrawLine(p,6,7,6,9);g.DrawLine(p,14,7,14,9);g.DrawLine(p,10,13,10,15);break;
                case Glyph.Launch:
                    g.DrawLines(p,new[]{new Point(8,4),new Point(3,4),new Point(3,17),new Point(16,17),new Point(16,12)});
                    g.DrawLine(p,9,11,17,3);g.DrawLine(p,11,3,17,3);g.DrawLine(p,17,3,17,9);break;
                case Glyph.Pulse:
                    g.DrawLines(p,new[]{new Point(1,10),new Point(5,10),new Point(8,3),new Point(12,17),new Point(15,10),new Point(19,10)});break;
                case Glyph.Speed:
                    g.DrawArc(p,2,4,16,16,150,240);g.DrawLine(p,10,12,14,8);g.DrawLine(p,6,16,14,16);break;
                case Glyph.Power:
                    g.DrawArc(p,2,2,16,16,-55,290);g.DrawLine(p,10,1,10,10);break;
                case Glyph.Clear:
                    g.DrawLine(p,3,5,17,5);g.DrawLine(p,8,2,12,2);
                    g.DrawLines(p,new[]{new Point(5,5),new Point(6,18),new Point(14,18),new Point(15,5)});break;
                case Glyph.Route:
                    g.DrawEllipse(p,1,8,4,4);g.DrawEllipse(p,14,2,4,4);g.DrawEllipse(p,14,14,4,4);
                    g.DrawBezier(p,5,10,11,10,8,4,14,4);g.DrawBezier(p,5,10,11,10,8,16,14,16);break;
                case Glyph.Fast:
                    g.DrawPolygon(p,new[]{new Point(11,1),new Point(3,12),new Point(9,12),new Point(8,19),new Point(17,7),new Point(11,7)});break;
                case Glyph.Backup:
                    g.DrawArc(p,2,2,16,16,180,148);g.DrawLine(p,17,7,17,2);g.DrawLine(p,17,7,12,7);
                    g.DrawArc(p,2,2,16,16,0,148);g.DrawLine(p,3,13,3,18);g.DrawLine(p,3,13,8,13);break;
                case Glyph.Balance:
                    g.DrawLine(p,3,4,17,4);g.DrawLine(p,3,10,17,10);g.DrawLine(p,3,16,17,16);
                    g.DrawLine(p,7,2,7,6);g.DrawLine(p,13,8,13,12);g.DrawLine(p,7,14,7,18);break;
            }
        }
    }
}
