using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProxyHub {
    sealed class Appearance {
        public bool Amber=true;
        internal static bool Read(string folder) {
            string path=Path.Combine(folder,"appearance.json");
            try {return !File.Exists(path) || Settings.Decode<Appearance>(File.ReadAllText(path)).Amber;}
            catch(Exception){return true;}
        }
    }

    // Text is drawn at the monitor's pixel density, including the badge.
    sealed class Wordmark : Control {
        public bool Amber;
        public Wordmark() {
            SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);
            AccessibleName=Brand.Name;
            TabStop=false;
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            var fmt=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine;
            const string prefix="Proxy";
            int pad=Math.Max(2,Font.Height/9);
            int iconSize=(int)(Font.Height*.79);
            var form=FindForm();
            if(form!=null && form.Icon!=null)
                g.DrawIcon(form.Icon,new Rectangle(0,(Height-iconSize)/2,iconSize,iconSize));
            int start=iconSize+pad*3;
            TextRenderer.DrawText(g,prefix,Font,new Rectangle(start,0,Width-start,Height),ForeColor,fmt);
            int end=start+TextRenderer.MeasureText(g,prefix,Font,Size.Empty,fmt).Width;
            end=DrawBadge(g,fmt,end+pad,pad);
            int suffix=end+pad*3;
            using(var small=new Font("Segoe UI",Font.Height*.52f,FontStyle.Regular,GraphicsUnit.Pixel)) {
                TextRenderer.DrawText(g,"Desktop",small,new Rectangle(suffix,pad,Width-suffix,Height),
                    Amber?Surface.Hint:Surface.Muted,fmt);
            }
        }
        int DrawBadge(Graphics g,TextFormatFlags fmt,int left,int pad) {
            int width=TextRenderer.MeasureText(g,"Hub",Font,Size.Empty,fmt).Width+2*pad;
            int h=Math.Min(Height-2,Font.Height+pad/2);
            var box=new Rectangle(left,(Height-h)/2,width,h);
            var fill=Amber?Surface.Orange:Surface.Sea;
            ActionButton.Panel(g,box,pad,fill,fill);
            TextRenderer.DrawText(g,"Hub",Font,box,Amber?Color.Black:Color.White,fmt|TextFormatFlags.HorizontalCenter);
            return box.Right;
        }
    }

    sealed class ThemeCheck : CheckBox {
        public bool Amber;
        public ThemeCheck(){Cursor=Cursors.Hand;DoubleBuffered=true;}
        protected override void OnPaint(PaintEventArgs e) {
            // CheckBox is opaque. WinForms can reuse the previous button's buffer.
            var g=e.Graphics;
            g.Clear(BackColor);
            int h=Math.Max(12,Height*3/5), w=h*2, y=(Height-h)/2, pad=Math.Max(2,h/7);
            var muted=Amber?Surface.Hint:Surface.Muted;
            var track=Enabled && Checked?(Amber?Surface.Orange:Surface.Sea):(Amber?Surface.Edge:Surface.LightEdge);
            ActionButton.Panel(g,new Rectangle(0,y,w,h),(h-1)/2,track,track);
            using(var knob=new SolidBrush(Checked && Enabled && Amber?Surface.Header:Color.White))
                g.FillEllipse(knob,(Checked?w-h:0)+pad,y+pad,h-2*pad-1,h-2*pad-1);
            int x=w+h/2;
            TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Width-x,Height),Enabled?ForeColor:muted,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle,ForeColor,BackColor);
        }
    }

    // The native disabled combo box ignores BackColor. Paint the closed face
    // after Windows handles input, leaving keyboard and dropdown behaviour intact.
    sealed class ThemeCombo : ComboBox {
        internal bool Amber;
        public ThemeCombo() {DrawMode=DrawMode.OwnerDrawFixed;}
        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            ItemHeight=Font.Height+4;
        }
        protected override void OnDrawItem(DrawItemEventArgs e) {
            if(e.Index<0)return;
            bool selected=(e.State & DrawItemState.Selected)!=0;
            Color bg=selected?(Amber?Surface.Orange:Surface.Sea):BackColor;
            Color fg=selected?(Amber?Color.Black:Color.White):ForeColor;
            using(var b=new SolidBrush(bg))e.Graphics.FillRectangle(b,e.Bounds);
            TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,e.Bounds,fg,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            if(!IsHandleCreated || (m.Msg!=15 && m.Msg!=0x317 && m.Msg!=0x318))return;
            using(var g=m.Msg==15||m.WParam==IntPtr.Zero?CreateGraphics():Graphics.FromHdc(m.WParam)) {
                int w=ClientSize.Width,h=ClientSize.Height;
                if(w<12 || h<10)return;
                var fg=Enabled?ForeColor:Amber?Surface.Hint:Surface.Muted;
                using(var b=new SolidBrush(BackColor))g.FillRectangle(b,ClientRectangle);
                using(var p=new Pen(Focused?(Amber?Surface.Orange:Surface.Sea):(Amber?Surface.Edge:Surface.LightEdge)))g.DrawRectangle(p,0,0,w-1,h-1);
                TextRenderer.DrawText(g,Text,Font,new Rectangle(5,0,w-h-4,h),fg,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
                int x=w-h/2,y=h/2,r=Math.Max(3,h/7);
                using(var pen=new Pen(fg,1.5f)) {
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    g.DrawLines(pen,new[]{new Point(x-r,y-r/2),new Point(x,y+r/2),new Point(x+r,y-r/2)});
                }
            }
        }
    }

    sealed class TrayRenderer : ToolStripProfessionalRenderer {
        internal bool Amber;
        Color MenuColor {get{return Amber?Surface.Card:Color.White;}}
        public TrayRenderer(){RoundedEdges=false;}
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(MenuColor);}
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
            using(var b=new SolidBrush(e.Item.Selected?(Amber?Surface.Orange:Surface.Sea):MenuColor))
                e.Graphics.FillRectangle(b,new Rectangle(Point.Empty,e.Item.Size));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
            e.TextColor=e.Item.Selected?(Amber?Color.Black:Color.White):(Amber?Surface.TextMain:Surface.Ink);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
            e.Graphics.DrawRectangle(Pens.DimGray,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
            e.Graphics.DrawLine(Pens.DimGray,8,e.Item.Height/2,e.Item.Width-8,e.Item.Height/2);
        }
    }

    partial class Surface {
        internal static readonly Color Orange=Color.FromArgb(255,157,19),Card=Color.FromArgb(31,33,38),
            LightEdge=Color.FromArgb(103,126,147),Night=Color.FromArgb(17,18,21),Edge=Color.FromArgb(122,130,144),Warm=Color.FromArgb(51,39,24),
            TextMain=Color.FromArgb(244,244,245),Hint=Color.FromArgb(185,185,191),
            Header=Color.FromArgb(24,25,29),Good=Color.FromArgb(112,222,173);
        internal bool Amber {get;private set;}
        readonly Dictionary<Label,Color> labelColors=new Dictionary<Label,Color>();
        static readonly Icon AmberIcon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        static readonly Icon LightIcon=LoadLightIcon();
        static Icon LoadLightIcon() {
            using(var data=typeof(Surface).Assembly.GetManifestResourceStream("light.ico"))
            using(var image=new Icon(data,32,32))return (Icon)image.Clone();
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr handle,int attr,ref int value,int length);
        [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)] static extern int SetWindowTheme(IntPtr handle,string app,string sub);
        void StyleWindow() {
            if(!IsHandleCreated)return;
            int dark=Amber?1:0;
            if(DwmSetWindowAttribute(Handle,20,ref dark,4)!=0)DwmSetWindowAttribute(Handle,19,ref dark,4);
            foreach(Control c in Controls) {
                if(c.IsHandleCreated && (c is TextBox || c is NumericUpDown || c is ComboBox))
                    SetWindowTheme(c.Handle,Amber?"DarkMode_Explorer":null,null);
            }
        }
        Color Background(Color original) {
            if(!Amber)return original==Ink?Color.White:original;
            if(original==Ink)return Header;
            if(original==Pale)return Warm;
            if(original==Color.White)return Card;
            return Night;
        }
        Color Letter(Color tone) {
            if(!Amber)return tone;
            if(tone==Ink)return TextMain;
            if(tone==Muted)return Hint;
            if(tone==Sea)return Good;
            if(tone==Color.Firebrick)return Color.Salmon;
            return tone;
        }
        protected void Tint(Label label, Color color) {
            labelColors[label]=color;
            label.ForeColor=Letter(color);
        }
        protected void StyleButton(ActionButton button,bool accent) {
            Color fill=Amber?Orange:Sea;
            Color border=accent?fill:Amber?Edge:LightEdge;
            if(button.FlatAppearance.BorderColor==border)return;
            button.Accent=accent;
            button.BackColor=accent?fill:Amber?Color.FromArgb(42,45,52):Color.White;
            button.ForeColor=accent?(Amber?Color.Black:Color.White):Amber?TextMain:Ink;
            button.FlatAppearance.BorderColor=border;
            button.FlatAppearance.MouseOverBackColor=accent?(Amber?Color.FromArgb(255,180,55):Color.FromArgb(0,95,83)):
                Amber?Color.FromArgb(57,57,61):Color.FromArgb(231,238,244);
            button.FlatAppearance.MouseDownBackColor=accent?(Amber?Color.FromArgb(228,131,0):Color.FromArgb(0,78,69)):
                Amber?Color.FromArgb(72,62,46):Color.FromArgb(218,230,239);
        }
        internal void ApplyLook(bool amber) {
            Amber=amber;
            SuspendLayout();
            try {
                BackColor=Background(Cloud);
                ForeColor=Letter(Ink);
                Icon=Amber?AmberIcon:LightIcon;
                foreach(var item in layout) {
                    var c=item.Key;
                    Color area=Cloud;
                    foreach(var sheet in sheets)if(sheet.Key.Contains(item.Value)){area=sheet.Value;break;}
                    if(c is Label) {
                        c.BackColor=Background(area);
                        c.ForeColor=Letter(labelColors[(Label)c]);
                    } else if(c is Wordmark) {
                        c.BackColor=Background(area);c.ForeColor=ForeColor;((Wordmark)c).Amber=Amber;
                    } else if(c is CaptionButton) {
                        c.BackColor=Background(Ink);
                        c.ForeColor=ForeColor;
                    } else if(c is ActionButton) {
                        var button=(ActionButton)c;
                        button.Surround=Background(area);
                        button.DisabledText=Letter(Muted);
                        StyleButton(button,button.Accent);
                    } else if(c is ThemeCheck) {
                        ((ThemeCheck)c).Amber=Amber;
                        c.BackColor=Background(area);
                        c.ForeColor=ForeColor;
                    } else {
                        c.BackColor=Amber?Night:Cloud;
                        c.ForeColor=ForeColor;
                        if(c is ThemeCombo)((ThemeCombo)c).Amber=Amber;
                    }
                }
                StyleWindow();
            } finally {ResumeLayout(true);Invalidate(true);}
        }
    }
}
