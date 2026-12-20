using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ProxyHub {
    partial class Surface : Form {
        internal static readonly Color Ink=ThemePalette.Day["Ink"], Muted=ThemePalette.Day["Muted"],
            Sea=ThemePalette.Day["Good"], Cloud=ThemePalette.Day["Base"];
        protected Surface(string title,int w,int h) {
            Text=title; BackColor=Cloud;
            Font=new Font("Microsoft YaHei UI",9.5f);
            ForeColor=Ink;
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.CenterScreen;
            FormBorderStyle=FormBorderStyle.None;
            MaximizeBox=false;
            DoubleBuffered=true;
            designSize=ClientSize=new Size(w,h);
        }
        protected int ContentTop;
        protected T Add<T>(T c,int x,int y,int w,int h) where T:Control {
            y+=ContentTop;
            c.SetBounds(x,y,w,h);
            Controls.Add(c);
            layout.Add(c,new Rectangle(x,y,w,h));
            return c;
        }
        protected Label L(string text,int x,int y,int w,int h,Color color,float size=9.5f,bool bold=false) {
            var label=Add(new Label { Text=text,ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,
                Font=new Font("Microsoft YaHei UI",size,bold ? FontStyle.Bold:FontStyle.Regular),
                UseMnemonic=false,AutoEllipsis=true },x,y,w,h);
            Tint(label,color);
            return label;
        }
        protected ActionButton B(string text,int x,int y,int w,Action click,bool accent=false,Glyph symbol=Glyph.None,int height=34) {
            var b=Add(new ActionButton {Text=text,Symbol=symbol,Cursor=Cursors.Hand,Accent=accent},x,y,w,height);
            b.Click+=delegate {click();};
            return b;
        }
        protected ComboBox Pick(string[] items,int choice,int x,int y,int width,int height=30) {
            var box=Add(new ThemeCombo {DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat},x,y,width,height);
            box.Items.AddRange(items); box.SelectedIndex=choice;
            return box;
        }
        readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<Rectangle,Color>> sheets=
            new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<Rectangle,Color>>();
        protected void Sheet(int x,int y,int w,int h,Color color) {
            sheets.Add(new System.Collections.Generic.KeyValuePair<Rectangle,Color>(new Rectangle(x,y,w,h),color));
        }
        protected void Divider(int x,int y,int w,int h=1) {
            Sheet(x,y,w,h,Muted);
        }
        void EnsureBackgroundCache() {
            int w=Math.Max(1,ClientSize.Width), h=Math.Max(1,ClientSize.Height);
            if(bgCache!=null && bgCache.Width==w && bgCache.Height==h && bgCacheAmber==Amber) return;
            InvalidateBackgroundCache();
            bgCache=new Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            bgCacheAmber=Amber;
            using(var g=Graphics.FromImage(bgCache)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.Clear(BackColor);
                Color divider=Amber?CardBorder:LightCardBorder;
                using(var line=new SolidBrush(divider)) {
                    foreach(var sheet in sheets) {
                        if(sheet.Value==Muted)continue;
                        var r=Pixels(sheet.Key);
                        if(sheet.Value==Ink) {
                            using(var brush=new SolidBrush(Background(Ink)))g.FillRectangle(brush,r);
                            g.FillRectangle(line,r.Left,r.Top==0?r.Bottom-1:r.Top,r.Width,1);
                        } else {
                            ActionButton.Panel(g,r,Px(12),Background(sheet.Value),divider);
                        }
                    }
                    foreach(var sheet in sheets) {
                        if(sheet.Value!=Muted)continue;
                        var r=Pixels(sheet.Key);
                        g.FillRectangle(line,r.X,r.Y,sheet.Key.Width==1?1:r.Width,sheet.Key.Height==1?1:r.Height);
                    }
                }
                if(!win11Rounded) {
                    ControlPaint.DrawBorder(g,new Rectangle(0,0,w,h),Amber?Edge:LightEdge,ButtonBorderStyle.Solid);
                }
            }
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            if(this is Desk){e.Graphics.Clear(BackColor);return;}
            EnsureBackgroundCache();
            var clip=e.ClipRectangle;
            if(clip.Width<=0 || clip.Height<=0) return;
            e.Graphics.DrawImage(bgCache,clip,clip,GraphicsUnit.Pixel);
        }
        protected void Warn(string message) {
            MessageBox.Show(this,message,Brand.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    sealed class ThemeInput : Control {
        readonly TextBox box;
        Color surround, fieldBack, borderColor, focusColor;
        bool amber, hover, focused;
        public ThemeInput() {
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
            box=new TextBox { BorderStyle=BorderStyle.None };
            box.GotFocus+=delegate { focused=true; Invalidate(); };
            box.LostFocus+=delegate { focused=false; Invalidate(); };
            box.MouseEnter+=delegate { if(!hover){ hover=true; Invalidate(); } };
            box.MouseLeave+=delegate { if(hover){ hover=false; Invalidate(); } };
            box.TextChanged+=delegate { OnTextChanged(EventArgs.Empty); };
            Controls.Add(box);
        }
        public override string Text { get{return box.Text;} set{box.Text=value;} }
        internal void SelectText() {box.Focus();box.SelectAll();}
        public bool Multiline { get{return box.Multiline;} set{box.Multiline=value; LayoutInner();} }
        public bool AcceptsReturn { get{return box.AcceptsReturn;} set{box.AcceptsReturn=value;} }
        public bool WordWrap { get{return box.WordWrap;} set{box.WordWrap=value;} }
        public ScrollBars ScrollBars { get{return box.ScrollBars;} set{box.ScrollBars=value;} }
        internal void ApplyTheme(bool isAmber, Color sur, Color bg, Color fg, Color edge, Color focus) {
            amber=isAmber; surround=sur; fieldBack=bg; borderColor=edge; focusColor=focus;
            BackColor=fieldBack; ForeColor=fg;
            box.BackColor=fieldBack; box.ForeColor=fg;
            Invalidate();
        }
        void LayoutInner() {
            if(Width<10 || Height<10) return;
            box.Font=Font;
            int padX=Math.Max(6,Height/10);
            if(box.Multiline) {
                int pad=Math.Max(6,Math.Min(12,Width/36));
                box.SetBounds(pad,pad,Math.Max(1,Width-pad*2),Math.Max(1,Height-pad*2));
            } else {
                int th=box.PreferredHeight;
                int y=Math.Max(2,(Height-th)/2);
                box.SetBounds(padX,y,Math.Max(1,Width-padX*2),th);
            }
        }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); LayoutInner(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); LayoutInner(); }
        protected override void OnMouseEnter(EventArgs e) { hover=true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover=false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); box.Focus(); }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(surround.IsEmpty?BackColor:surround);
            int radius=box.Multiline?Math.Max(6,Math.Min(12,Width/32)):Math.Max(6,Height/4);
            Color stroke=focused?focusColor:hover?(amber?Surface.Hint:Surface.Muted):borderColor;
            ActionButton.Panel(g,ClientRectangle,radius,fieldBack,stroke);
        }
    }

    sealed class ThemeNumber : Control {
        readonly TextBox box;
        int min=1, max=65535, val=1;
        Color surround, fieldBack, borderColor, focusColor;
        bool amber, focused;
        int hoverBtn, pressBtn; // 0=none, 1=up, 2=down
        public ThemeNumber() {
            DoubleBuffered=true;
            SetStyle(ControlStyles.ResizeRedraw,true);
            box=new TextBox { BorderStyle=BorderStyle.None, TextAlign=HorizontalAlignment.Left };
            box.GotFocus+=delegate { focused=true; Invalidate(); };
            box.LostFocus+=delegate { focused=false; CommitText(); Invalidate(); };
            box.KeyDown+=OnBoxKeyDown;
            box.MouseWheel+=OnBoxWheel;
            Controls.Add(box);
        }
        public int Minimum { get{return min;} set{min=value; Value=val;} }
        public int Maximum { get{return max;} set{max=value; Value=val;} }
        internal bool MatchesInput(int candidate) {
            int n;
            return int.TryParse(box.Text.Trim(),out n) && n==candidate;
        }
        public int Value {
            get { CommitText(); return val; }
            set {
                int clamped=Math.Max(min,Math.Min(max,value));
                val=clamped;
                string s=clamped.ToString();
                if(box.Text!=s) box.Text=s;
            }
        }
        void CommitText() {
            int parsed;
            if(int.TryParse(box.Text.Trim(),out parsed)) val=Math.Max(min,Math.Min(max,parsed));
            string s=val.ToString();
            if(box.Text!=s) box.Text=s;
        }
        void Step(int delta) {
            Value=Value+delta;
            box.Focus();
            box.SelectionStart=box.Text.Length;
            Invalidate();
        }
        void OnBoxKeyDown(object sender, KeyEventArgs e) {
            if(e.KeyCode==Keys.Up) { Step(1); e.Handled=true; e.SuppressKeyPress=true; }
            else if(e.KeyCode==Keys.Down) { Step(-1); e.Handled=true; e.SuppressKeyPress=true; }
            else if(e.KeyCode==Keys.Enter) { CommitText(); e.Handled=true; e.SuppressKeyPress=true; }
        }
        void OnBoxWheel(object sender, MouseEventArgs e) {
            if(e.Delta>0) Step(1);
            else if(e.Delta<0) Step(-1);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); OnBoxWheel(this,e); }
        int StepperWidth { get { return Math.Max(18,Height*3/4); } }
        int HitButton(Point p) {
            if(p.X<Width-StepperWidth) return 0;
            return p.Y<Height/2?1:2;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int h=HitButton(e.Location);
            Cursor=h>0?Cursors.Hand:Cursors.IBeam;
            if(h!=hoverBtn) { hoverBtn=h; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) {
            base.OnMouseLeave(e);
            if(hoverBtn!=0 || pressBtn!=0) { hoverBtn=0; pressBtn=0; Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left) return;
            int h=HitButton(e.Location);
            if(h==0) { box.Focus(); return; }
            pressBtn=h;
            Step(h==1?1:-1);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if(pressBtn!=0) { pressBtn=0; Invalidate(); }
        }
        internal void ApplyTheme(bool isAmber, Color sur, Color bg, Color fg, Color edge, Color focus) {
            amber=isAmber; surround=sur; fieldBack=bg; borderColor=edge; focusColor=focus;
            BackColor=fieldBack; ForeColor=fg;
            box.BackColor=fieldBack; box.ForeColor=fg;
            Invalidate();
        }
        void LayoutInner() {
            if(Width<20 || Height<10) return;
            box.Font=Font;
            int padX=Math.Max(6,Height/4);
            int th=box.PreferredHeight;
            int y=Math.Max(2,(Height-th)/2);
            int sw=StepperWidth;
            box.SetBounds(padX,y,Math.Max(1,Width-sw-padX-4),th);
        }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); LayoutInner(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); LayoutInner(); }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(surround.IsEmpty?BackColor:surround);
            int radius=Math.Max(6,Height/4);
            Color stroke=focused?focusColor:hoverBtn>0?(amber?Surface.Hint:Surface.Muted):borderColor;
            ActionButton.Panel(g,ClientRectangle,radius,fieldBack,stroke);

            int sw=StepperWidth;
            int sx=Width-sw;
            int midY=Height/2;
            Color sep=Color.FromArgb(110,borderColor);
            using(var pen=new Pen(sep)) {
                g.DrawLine(pen,sx,3,sx,Height-4);
                g.DrawLine(pen,sx+2,midY,Width-3,midY);
            }
            for(int b=1;b<=2;b++) {
                if(hoverBtn==b || pressBtn==b) {
                    var btnRect=b==1?new Rectangle(sx+1,2,sw-3,midY-2):new Rectangle(sx+1,midY+1,sw-3,Height-midY-3);
                    Color hi=pressBtn==b?(amber?ThemePalette.Night["Wash"]:Color.FromArgb(215,224,236)):
                        (amber?ThemePalette.Night["Hover"]:Color.FromArgb(234,240,248));
                    using(var br=new SolidBrush(hi)) g.FillRectangle(br,btnRect);
                }
            }
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float cx=sx+sw/2f;
            float dx=Math.Max(2.5f,Height/10f);
            float dy=Math.Max(1.6f,Height/16f);
            Color glyphColor=amber?Surface.Hint:Surface.Muted;
            using(var penUp=new Pen(hoverBtn==1?ForeColor:glyphColor,Math.Max(1.3f,Height/22f)))
            using(var penDn=new Pen(hoverBtn==2?ForeColor:glyphColor,Math.Max(1.3f,Height/22f))) {
                penUp.StartCap=penUp.EndCap=LineCap.Round;
                penDn.StartCap=penDn.EndCap=LineCap.Round;
                float cy1=midY/2f+1f;
                g.DrawLines(penUp,new[]{new PointF(cx-dx,cy1+dy),new PointF(cx,cy1-dy),new PointF(cx+dx,cy1+dy)});
                float cy2=midY+(Height-midY)/2f-1f;
                g.DrawLines(penDn,new[]{new PointF(cx-dx,cy2-dy),new PointF(cx,cy2+dy),new PointF(cx+dx,cy2-dy)});
            }
        }
    }

    sealed class Options : Surface {
        public Settings Result;
        ThemeNumber Number(int n,int x,int y,int min=1,int max=65535) {
            return Add(new ThemeNumber {Minimum=min,Maximum=max,Value=n},x,y,102,30);
        }
        internal const int WindowWidth=904;
        public Options(Settings source,bool amber=true) : base(Brand.Name+" · 设置",WindowWidth,634) {
            StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=false;
            Add(new Wordmark {Font=new Font("Segoe UI",13f,FontStyle.Bold)},26,11,212,36);
            Divider(244,15,1,28);
            L("设置",264,12,282,34,Ink,11,true);
            Sheet(0,0,WindowWidth,58,Ink);
            InstallCaption(58);
            ContentTop=58;
            Result=source.Copy();
            Sheet(24,78,364,248,Color.White);
            Sheet(24,340,364,208,Color.White);
            Sheet(404,78,476,332,Color.White);
            Sheet(404,424,476,124,Color.White);
            L("本机端口",42,32,156,32,Ink,12,true);
            L("统一入口",42,76,106,30,Ink);
            var port=Number(source.Port,161,76);
            port.AccessibleName="统一入口端口";
            L("仅本机",278,76,92,30,Muted,9);
            L("客户端",42,118,106,24,Muted,9);
            L("端口",161,118,90,24,Muted,9);
            L("上游协议",278,118,92,24,Muted,9);
            var ports=new ThemeNumber[3];
            var protocols=new ComboBox[3];
            for(int i=0;i<3;i++) {
                int y=146+i*38;
                L(Settings.Labels[i],42,y,109,30,Ink);
                ports[i]=Number(source.Ports[i],161,y);
                protocols[i]=Pick(new[]{"http","socks5"},source.Protocols[i]=="http"?0:1,278,y,92,30);
                ports[i].AccessibleName=Settings.Labels[i]+" 端口";
                protocols[i].AccessibleName=Settings.Labels[i]+" 上游协议";
            }
            L("测速与直连",42,295,245,30,Ink,12,true);
            L("测速地址",42,338,68,30,Muted);
            var url=Add(new ThemeInput {Text=source.TestUrl,Font=new Font("Segoe UI",9.5f),AccessibleName="测速地址"},114,338,256,30);
            L("测速间隔（秒）",42,387,178,30,Muted);
            var interval=Number(source.Interval,268,387,15,3600);
            interval.AccessibleName="测速间隔（秒）";
            L("直连超时（毫秒）",42,436,192,30,Muted);
            var timeout=Number(source.DirectTimeout,268,436,500,5000);
            timeout.AccessibleName="直连超时（毫秒）";
            L("智能分流规则",424,32,232,32,Ink,12,true);
            var rules=Add(new ThemeInput {Multiline=true,AcceptsReturn=true,Text=source.Rules,WordWrap=false,
                AccessibleName="智能分流规则",Font=new Font(MonoFontName,9.5f),ScrollBars=ScrollBars.Both},424,76,436,196);
            B("恢复默认规则",726,31,134,delegate {rules.Text=new Settings().Rules;});
            L("从上到下匹配。每行填写域名或 @程序.exe，空格后填写目标。\r\n可选 Phantom、Clash、v2rayN、Fast、Balance、DIRECT、\r\nREJECT 或 Antigravity 专用组。",424,278,436,68,Muted,9);
            var watch=Add(new ThemeCheck {Text="Antigravity 自动选线",Checked=source.WatchAntigravity,
                Font=new Font("Microsoft YaHei UI",10f,FontStyle.Bold)},424,380,208,34);
            L("首选",644,381,48,32,Muted,9);
            var ag=Pick(Settings.Labels,source.AgPreferred,700,381,160,32);
            ag.AccessibleName="Antigravity 首选线路";
            L("开启后检测专用组的接口，并在本机检查新增日志中的地区错误。\r\n切换线路后，请重新发送失败的消息。",424,423,436,52,Muted,9);
            L("直连使用本机 DNS，目标可看到本机出口 IP。",24,515,496,36,Muted,9);
            CancelButton=B("取消",632,514,104,delegate {Close();},false,Glyph.None,40);
            B("应用设置",752,514,128,delegate {
                Result.Port=port.Value;Result.Interval=interval.Value;Result.DirectTimeout=timeout.Value;
                Result.TestUrl=url.Text.Trim();Result.Rules=rules.Text;
                Result.WatchAntigravity=watch.Checked;Result.AgPreferred=ag.SelectedIndex;
                for(int i=0;i<3;i++){Result.Ports[i]=ports[i].Value;Result.Protocols[i]=protocols[i].Text;}
                try {Result.Config();DialogResult=DialogResult.OK;}
                catch(Exception ex){Warn(ex.Message);}
            },true,Glyph.None,40);
            ApplyLook(amber);
        }
    }
}
