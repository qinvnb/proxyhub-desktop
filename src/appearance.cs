using System;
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

    // Text is drawn at the monitor's pixel density, including the wordmark.
    sealed class Wordmark : Control {
        public bool Amber;
        Font smallFont;
        public Wordmark() {
            SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);
            AccessibleName=Brand.Name;
            TabStop=false;
        }
        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            if(smallFont!=null) smallFont.Dispose();
            smallFont=new Font("Segoe UI",Math.Max(8f,Font.Height*.50f),FontStyle.Regular,GraphicsUnit.Pixel);
        }
        protected override void Dispose(bool disposing) {
            if(disposing && smallFont!=null) { smallFont.Dispose(); smallFont=null; }
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(BackColor);
            var fmt=TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine;
            const string prefix="ProxyHub";
            int pad=Math.Max(2,Font.Height/9);
            int iconSize=(int)(Font.Height*.92);
            var form=FindForm();
            if(form!=null && form.Icon!=null)
                g.DrawIcon(form.Icon,new Rectangle(0,(Height-iconSize)/2,iconSize,iconSize));
            int start=iconSize+pad*4;
            TextRenderer.DrawText(g,prefix,Font,new Rectangle(start,0,Width-start,Height),ForeColor,fmt);
            int end=start+TextRenderer.MeasureText(g,prefix,Font,Size.Empty,fmt).Width;
            int suffix=end+pad*3;
            if(smallFont!=null) {
                TextRenderer.DrawText(g,"Desktop",smallFont,new Rectangle(suffix,pad,Width-suffix,Height),
                    Amber?Surface.Hint:Surface.Muted,fmt);
            }
        }
    }

    sealed class ThemeCheck : CheckBox {
        public bool Amber;
        float knobT;
        bool initialized;
        readonly Func<bool> animStep;
        public ThemeCheck(){
            Cursor=Cursors.Hand;
            DoubleBuffered=true;
            animStep=TickKnob;
        }
        bool TickKnob() {
            if(IsDisposed || Disposing) return false;
            float target=Checked?1f:0f;
            float delta=target-knobT;
            if(Math.Abs(delta)<0.04f) {
                knobT=target;
                Invalidate();
                return false;
            }
            knobT+=delta*0.36f;
            Invalidate();
            return true;
        }
        protected override void OnCheckedChanged(EventArgs e) {
            base.OnCheckedChanged(e);
            if(!initialized || !IsHandleCreated || !Visible) {
                initialized=true;
                knobT=Checked?1f:0f;
                Invalidate();
            } else {
                UiAnimator.Run(animStep);
            }
        }
        protected override void OnPaint(PaintEventArgs e) {
            // CheckBox is opaque. WinForms can reuse the previous button's buffer.
            // Keep all drawing >= y=4 so top pixel row stays pure BackColor.
            var g=e.Graphics;
            g.Clear(BackColor);
            int h=Math.Max(12,Height*3/5), w=h*2, y=(Height-h)/2, pad=Math.Max(2,h/7);
            var muted=Amber?Surface.Hint:Surface.Muted;
            Color offTrack=Surface.Colors(Amber)["Off"];
            Color onTrack=Surface.Colors(Amber)["Solid"];
            Color track=Enabled?UiAnimator.Blend(offTrack,onTrack,knobT):offTrack;
            Color border=Enabled && Checked?track:(Amber?Surface.Edge:Surface.LightEdge);
            ActionButton.Panel(g,new Rectangle(0,y,w,h),(h-1)/2,track,border);
            int d=h-2*pad-1;
            float kx=pad+(w-h)*knobT;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var shadow=new SolidBrush(Color.FromArgb(40,0,0,0)))
                g.FillEllipse(shadow,kx,y+pad+1,d,d);
            using(var knob=new SolidBrush(Enabled && Checked?Surface.Colors(Amber)["OnSolid"]:Color.White))
                g.FillEllipse(knob,kx,y+pad,d,d);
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
        internal Color Surround;
        bool hover;
        public ThemeCombo() {DrawMode=DrawMode.OwnerDrawFixed;Cursor=Cursors.Hand;}
        protected override void OnMouseEnter(EventArgs e){hover=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){hover=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            ItemHeight=Font.Height+6;
        }
        protected override void OnDrawItem(DrawItemEventArgs e) {
            if(e.Index<0)return;
            bool selected=(e.State & DrawItemState.Selected)!=0;
            Color bg=selected?(Surface.Colors(Amber)["Solid"]):(Amber?Surface.Card:Color.White);
            Color fg=selected?Surface.Colors(Amber)["OnSolid"]:(Amber?Surface.TextMain:Surface.Ink);
            using(var b=new SolidBrush(bg))e.Graphics.FillRectangle(b,e.Bounds);
            var textRect=new Rectangle(e.Bounds.X+6,e.Bounds.Y,Math.Max(1,e.Bounds.Width-12),e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,textRect,fg,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            if(!IsHandleCreated || (m.Msg!=15 && m.Msg!=0x317 && m.Msg!=0x318))return;
            using(var g=m.Msg==15||m.WParam==IntPtr.Zero?CreateGraphics():Graphics.FromHdc(m.WParam)) {
                int w=ClientSize.Width,h=ClientSize.Height;
                if(w<12 || h<10)return;
                Color surround=Surround.IsEmpty?BackColor:Surround;
                using(var sb=new SolidBrush(surround)) g.FillRectangle(sb,ClientRectangle);
                var fg=Enabled?ForeColor:Amber?Surface.Hint:Surface.Muted;
                Color face=Enabled?BackColor:surround;
                Color border=Focused?Surface.Colors(Amber)["Accent"]:hover && Enabled?(Amber?Surface.Hint:Surface.Muted):(Amber?Surface.Edge:Surface.LightEdge);
                ActionButton.Panel(g,new Rectangle(0,0,w,h),Math.Max(6,h/4),face,border);
                TextRenderer.DrawText(g,Text,Font,new Rectangle(8,0,Math.Max(1,w-h-6),h),fg,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
                int x=w-h/2,y=h/2,r=Math.Max(3,h/7);
                using(var pen=new Pen(fg,1.5f)) {
                    pen.StartCap=LineCap.Round;
                    pen.EndCap=LineCap.Round;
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
            var r=new Rectangle(4,1,Math.Max(1,e.Item.Width-8),Math.Max(1,e.Item.Height-2));
            if(e.Item.Selected) ActionButton.Panel(e.Graphics,r,5,Surface.Colors(Amber)["Solid"],Surface.Colors(Amber)["Solid"]);
            else using(var b=new SolidBrush(MenuColor)) e.Graphics.FillRectangle(b,new Rectangle(Point.Empty,e.Item.Size));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
            e.TextColor=e.Item.Selected?Surface.Colors(Amber)["OnSolid"]:(Amber?Surface.TextMain:Surface.Ink);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
            using(var p=new Pen(Amber?Surface.Edge:Surface.LightEdge))
                e.Graphics.DrawRectangle(p,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
            using(var p=new Pen(Amber?Surface.CardBorder:Surface.LightCardBorder))
                e.Graphics.DrawLine(p,10,e.Item.Height/2,e.Item.Width-10,e.Item.Height/2);
        }
    }

    partial class Surface {
        internal static readonly Color Card=ThemePalette.Night["Card"],
            LightEdge=Color.FromArgb(200,211,224), Night=ThemePalette.Night["Base"], Edge=Color.FromArgb(68,68,68),
            TextMain=ThemePalette.Night["Ink"], Hint=ThemePalette.Night["Muted"],
            Header=ThemePalette.Night["Rail"], Good=ThemePalette.Night["Good"],
            CardBorder=ThemePalette.Night["Edge"], LightCardBorder=ThemePalette.Day["Edge"],
            FieldDark=ThemePalette.Night["Rail"], FieldLight=Color.FromArgb(247,249,252),
            WarnTone=ThemePalette.Day["Warning"], WarnLight=ThemePalette.Night["Warning"],
            AccentTone=ThemePalette.Day["Accent"];
        internal static ThemePalette Colors(bool dark) {return dark?ThemePalette.Night:ThemePalette.Day;}
        internal bool Amber {get;private set;}
        bool win11Rounded;
        static readonly Icon AmberIcon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        static readonly Icon LightIcon=LoadLightIcon();
        static Icon LoadLightIcon() {
            using(var data=typeof(Surface).Assembly.GetManifestResourceStream("light.ico"))
            using(var image=new Icon(data,32,32))return (Icon)image.Clone();
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr handle,int attr,ref int value,int length);
        [DllImport("uxtheme.dll",CharSet=CharSet.Unicode)] static extern int SetWindowTheme(IntPtr handle,string app,string sub);
        static void ThemeInputHandles(Control root, bool amber) {
            foreach(Control c in root.Controls) {
                if(c.IsHandleCreated && (c is TextBox || c is NumericUpDown || c is ComboBox))
                    SetWindowTheme(c.Handle,amber?"DarkMode_Explorer":null,null);
                if(c.HasChildren) ThemeInputHandles(c, amber);
            }
        }
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr window,IntPtr rect,IntPtr region,uint flags);
        bool repaintQueued;
        bool CanRepaint {
            get {return !IsDisposed && !Disposing && IsHandleCreated && Visible && WindowState!=FormWindowState.Minimized;}
        }
        void RedrawFrame() {
            if(!CanRepaint)return;
            const uint InvalidateArea=1, Erase=4, AllChildren=0x80, UpdateNow=0x100;
            if(!RedrawWindow(Handle,IntPtr.Zero,IntPtr.Zero,InvalidateArea|Erase|AllChildren|UpdateNow))
                Invalidate(true);
        }
        // Show, restore and activation often arrive together. Paint once after
        // Windows has finished positioning the parent and all child HWNDs.
        void QueueFrame() {
            if(this is Desk)return;
            if(changingLook || repaintQueued || !CanRepaint)return;
            repaintQueued=true;
            BeginInvoke(new Action(delegate {
                if(!repaintQueued)return;
                repaintQueued=false;
                RedrawFrame();
            }));
        }
        protected override void OnVisibleChanged(EventArgs e) {
            base.OnVisibleChanged(e);
            QueueFrame();
        }
        protected override void OnResize(EventArgs e) {
            base.OnResize(e);
            QueueFrame();
        }
        protected override void OnActivated(EventArgs e) {
            base.OnActivated(e);
            QueueFrame();
        }
        void StyleWindow() {
            if(!IsHandleCreated)return;
            int dark=Amber?1:0;
            if(DwmSetWindowAttribute(Handle,20,ref dark,4)!=0)DwmSetWindowAttribute(Handle,19,ref dark,4);
            int round=2; // DWMWCP_ROUND
            bool rounded=DwmSetWindowAttribute(Handle,33,ref round,4)==0;
            if(rounded!=win11Rounded){win11Rounded=rounded;InvalidateBackgroundCache();}
            Color b=Amber?CardBorder:LightEdge;
            int colorRef=b.R | (b.G<<8) | (b.B<<16);
            DwmSetWindowAttribute(Handle,34,ref colorRef,4);
            if(!(this is Desk))ThemeInputHandles(this,Amber);
        }
        Color Background(Color original) {
            if(original==Ink)return Amber?Header:Color.White;
            if(original==Color.White)return Amber?Card:Color.White;
            return Amber?Night:Cloud;
        }
        internal Color Letter(Color tone) {
            if(!Amber) {
                if(tone==AccentTone) return AccentTone;
                if(tone==Color.Firebrick) return ThemePalette.Day["Danger"];
                return tone;
            }
            if(tone==AccentTone)return ThemePalette.Night["Accent"];
            if(tone==Ink)return TextMain;
            if(tone==Muted)return Hint;
            if(tone==Sea)return Good;
            if(tone==WarnTone)return WarnLight;
            if(tone==Color.Firebrick)return ThemePalette.Night["Danger"];
            return tone;
        }
        protected void Tint(Label label, Color color) {
            if(label.Tag is Color && (Color)label.Tag==color)return;
            label.Tag=color;
            label.ForeColor=Letter(color);
        }
        protected void StyleButton(ActionButton button,bool accent) {
            var palette=Colors(Amber);
            Color fill=palette["Solid"];
            Color border=accent?fill:Amber?Edge:LightEdge;
            if(button.FlatAppearance.BorderColor==border && button.Accent==accent)return;
            button.Accent=accent;
            button.BackColor=accent?fill:Amber?palette["Soft"]:Color.White;
            button.ForeColor=accent?palette["OnSolid"]:Amber?TextMain:Ink;
            button.FlatAppearance.BorderColor=border;
            button.FlatAppearance.MouseOverBackColor=accent?palette["SolidHover"]:palette["Hover"];
            button.FlatAppearance.MouseDownBackColor=accent?palette["SolidPressed"]:palette["Wash"];
        }
        void SetPalette(bool amber) {
            if(Amber!=amber)InvalidateBackgroundCache();
            Amber=amber;
            BackColor=Background(Cloud);
            ForeColor=Letter(Ink);
            Icon=Amber?AmberIcon:LightIcon;
            Color fieldBg=Amber?FieldDark:FieldLight;
            Color fieldBorder=Amber?Edge:LightEdge;
            Color accent=Colors(Amber)["Accent"];
            foreach(var item in layout) {
                var c=item.Key;
                Color area=Cloud;
                int bestArea=int.MaxValue;
                foreach(var sheet in sheets) {
                    if(sheet.Key.Contains(item.Value)) {
                        int a=sheet.Key.Width*sheet.Key.Height;
                        if(a<bestArea) { bestArea=a; area=sheet.Value; }
                    }
                }
                Color surround=Background(area);
                var button=c as ActionButton;
                if(button!=null) {
                    button.Surround=surround;
                    button.DisabledText=Letter(Muted);
                    StyleButton(button,button.Accent);
                    continue;
                }
                var input=c as ThemeInput;
                if(input!=null) {
                    input.ApplyTheme(amber,surround,fieldBg,ForeColor,fieldBorder,accent);
                    continue;
                }
                var num=c as ThemeNumber;
                if(num!=null) {
                    num.ApplyTheme(amber,surround,fieldBg,ForeColor,fieldBorder,accent);
                    continue;
                }
                bool field=c is TextBox || c is NumericUpDown || c is ThemeCombo;
                c.BackColor=field?fieldBg:surround;
                c.ForeColor=c is Label?Letter((Color)c.Tag):ForeColor;
                if(c is Wordmark)((Wordmark)c).Amber=Amber;
                if(c is ThemeCheck)((ThemeCheck)c).Amber=Amber;
                if(c is ThemeCombo) {
                    var cb=(ThemeCombo)c;
                    cb.Amber=Amber;
                    cb.Surround=surround;
                }
            }
            StyleWindow();
        }
    }
}
