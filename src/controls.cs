using System;
using System.Drawing;
using System.Windows.Forms;

namespace ProxyHub {
    partial class Surface : Form {
        internal static Color Ink=Color.FromArgb(25,43,65), Muted=Color.FromArgb(75,94,114),
            Sea=Color.FromArgb(0,112,98), Pale=Color.FromArgb(229,244,240), Cloud=Color.FromArgb(235,240,246);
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
        protected ComboBox Pick(string[] items,int choice,int x,int y,int width) {
            var box=Add(new ThemeCombo {DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat},x,y,width,30);
            box.Items.AddRange(items); box.SelectedIndex=choice;
            return box;
        }
        readonly System.Collections.Generic.Dictionary<Rectangle,Color> sheets=new System.Collections.Generic.Dictionary<Rectangle,Color>();
        protected void Sheet(int x,int y,int w,int h,Color color) {
            sheets.Add(new Rectangle(x,y,w,h),color);
        }
        protected void Divider(int x,int y,int w) {
            Sheet(x,y,w,1,Muted);
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(BackColor);
            var stroke=Amber?Color.FromArgb(82,88,102):Color.FromArgb(158,177,194);
            using(var line=new SolidBrush(stroke))
            foreach(var sheet in sheets) {
                var r=Pixels(sheet.Key);
                var fill=Background(sheet.Value);
                if(sheet.Value==Muted)g.FillRectangle(line,r.X,r.Y,r.Width,1);
                else if(sheet.Value==Ink) {
                    using(var brush=new SolidBrush(fill))g.FillRectangle(brush,r);
                    g.FillRectangle(line,r.Left,r.Bottom-1,r.Width,1);
                } else ActionButton.Panel(g,r,Px(12),fill,stroke);
            }
            ControlPaint.DrawBorder(g,ClientRectangle,Amber?Edge:LightEdge,ButtonBorderStyle.Solid);
        }
        protected void Warn(string message) {
            MessageBox.Show(this,message,Brand.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }

    sealed class Options : Surface {
        public Settings Result;
        NumericUpDown Number(int n,int x,int y,int min=1,int max=65535) {
            return Add(new NumericUpDown {Minimum=min,Maximum=max,Value=n,BorderStyle=BorderStyle.FixedSingle},x,y,102,28);
        }
        public Options(Settings source,bool amber=true) : base(Brand.Name+" · 设置",816,612) {
            StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=false;
            Add(new Wordmark {Font=new Font("Segoe UI",13f,FontStyle.Bold)},26,11,212,36);
            L("设置  /  端口与规则",258,12,282,34,Ink,11,true);
            Sheet(0,0,816,58,Ink);
            InstallCaption(58);
            ContentTop=58;
            Result=source.Copy();
            Sheet(24,78,364,442,Color.White);
            Sheet(408,78,384,442,Color.White);
            L("本机端口",42,32,156,32,Ink,12,true);
            L("统一入口",42,77,106,28,Muted);
            var port=Number(source.Port,161,78);
            L("客户端",42,118,106,25,Muted,9);
            L("端口",161,118,90,25,Muted,9);
            L("上游协议",278,118,92,25,Muted,9);
            var ports=new NumericUpDown[3];
            var protocols=new ComboBox[3];
            for(int i=0;i<3;i++) {
                int y=150+i*42;
                L(Settings.Labels[i],42,y,109,28,Ink);
                ports[i]=Number(source.Ports[i],161,y);
                protocols[i]=Pick(new[]{"http","socks5"},source.Protocols[i]=="http"?0:1,278,y,92);
            }
            Divider(42,ContentTop+270,328);
            L("测速与直连",42,280,245,31,Ink,11,true);
            L("测速地址",42,319,64,24,Muted);
            var url=Add(new TextBox {Text=source.TestUrl,BorderStyle=BorderStyle.FixedSingle,Font=new Font("Segoe UI",9.5f)},114,319,256,28);
            L("测速间隔（秒）",42,361,178,28,Muted);
            var interval=Number(source.Interval,268,362,15,3600);
            L("直连超时（毫秒）",42,405,192,28,Muted);
            var timeout=Number(source.DirectTimeout,268,406,500,5000);
            L("智能分流规则",426,32,174,32,Ink,12,true);
            var rules=Add(new TextBox {Multiline=true,AcceptsReturn=true,Text=source.Rules,WordWrap=false,
                BorderStyle=BorderStyle.FixedSingle,Font=new Font("Consolas",10),ScrollBars=ScrollBars.Both},426,78,348,252);
            B("恢复默认规则",640,32,134,delegate {rules.Text=new Settings().Rules;});
            L("每行填写域名后缀或 @程序.exe，用空格分隔目标。\r\n按顺序匹配，指定代理的规则优先于直连。\r\n可用目标为 Phantom、Clash、v2rayN、Fast、\r\nBalance、DIRECT、REJECT。",426,343,348,100,Muted,9);
            L("直连使用本机 DNS，目标可看到本机出口 IP。",24,490,496,36,Muted,9);
            CancelButton=B("取消",544,488,104,delegate {Close();},false,Glyph.None,40);
            B("应用设置",664,488,128,delegate {
                Result.Port=(int)port.Value;Result.Interval=(int)interval.Value;Result.DirectTimeout=(int)timeout.Value;
                Result.TestUrl=url.Text.Trim();Result.Rules=rules.Text;
                for(int i=0;i<3;i++){Result.Ports[i]=(int)ports[i].Value;Result.Protocols[i]=protocols[i].Text;}
                try {Result.Config();DialogResult=DialogResult.OK;}
                catch(Exception ex){Warn(ex.Message);}
            },true,Glyph.None,40);
            ApplyLook(amber);
        }
    }
}
