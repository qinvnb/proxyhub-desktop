using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProxyHub {
    sealed class RouteDialog : Surface {
        const int PageSize=7;
        readonly Timer timer=new Timer {Interval=3000};
        readonly Label note,summary;
        readonly ThemeInput search;
        readonly ActionButton pause;
        readonly ToolTip tips=new ToolTip {InitialDelay=400,ReshowDelay=150,AutoPopDelay=10000};
        readonly Label[] checks=new Label[3];
        readonly Label[,] cells=new Label[PageSize,4];
        readonly ActionButton back,forward,probe;
        readonly Engine engine;
        RouteRow[] source=new RouteRow[0],rows=new RouteRow[0];
        int page;
        bool busy,paused,requested;
        internal RouteDialog(Engine engine,Settings cfg,bool amber) : base(Brand.Name+" · 分流诊断",944,676) {
            this.engine=engine;
            StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=false;
            Add(new Wordmark {Font=new Font("Segoe UI",13f,FontStyle.Bold)},26,11,212,36);
            Divider(244,15,1,28);
            L("分流诊断",264,12,282,34,Ink,11,true);
            Sheet(0,0,944,58,Ink);
            InstallCaption(58);
            Sheet(20,74,904,178,Color.White);
            note=L("正在读取专用线路…",40,84,700,34,Ink,10.5f,true);
            probe=B("检测接口",774,84,130,delegate {RefreshRows(true);},false,Glyph.Pulse,34);
            for(int i=0;i<3;i++) {
                int y=126+i*28;
                L(Settings.Labels[i],40,y,127,26,Ink,9.5f,true);
                var port=L(cfg.Ports[i].ToString(),174,y,75,26,Muted,9.5f);
                port.Font=new Font(MonoFontName,9.5f);
                checks[i]=L("",260,y,644,26,Muted,9.5f);
            }
            L("TLS 正常表示能建立安全连接。模型是否完成回复，请以实际对话为准。",40,214,864,26,Muted,9);
            Sheet(20,266,904,330,Color.White);
            L("活动连接",40,277,140,34,Ink,11,true);
            L("筛选",286,278,44,32,Muted,9);
            search=Add(new ThemeInput {AccessibleName="筛选应用、域名、规则或端口"},336,278,328,32);
            tips.SetToolTip(search.Controls[0],"筛选应用、域名、规则或端口  Ctrl+F");
            B("清空",680,278,82,delegate {search.Text="";search.SelectText();},false,Glyph.None,32);
            pause=B("暂停刷新",778,278,126,TogglePause,false,Glyph.None,32);
            int[] x={40,218,524,730,918};
            string[] titles={"应用","目标地址","匹配规则","实际出口"};
            for(int col=0;col<4;col++) {
                int width=x[col+1]-x[col]-14;
                L(titles[col],x[col],318,width,29,Muted,9,true);
                for(int i=0;i<PageSize;i++)
                    cells[i,col]=L("",x[col],353+i*33,width,31,col==3?Sea:Ink,9.25f,col==3);
            }
            Divider(40,349,864);
            summary=L("等待连接…",24,614,506,40,Muted,9);
            back=B("上一页",548,614,104,delegate {page--;DrawRows();},false,Glyph.None,38);
            forward=B("下一页",668,614,104,delegate {page++;DrawRows();},false,Glyph.None,38);
            CancelButton=B("关闭",788,614,136,Close,true,Glyph.None,38);
            search.TextChanged+=delegate {page=0;FilterRows();};
            ApplyLook(amber);
            DrawRows();
            timer.Tick+=delegate {RefreshRows(false);};
            Shown+=delegate {timer.Start();RefreshRows(false);};
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys key) {
            if(key==(Keys.Control|Keys.F)){search.SelectText();return true;}
            if(key==Keys.Escape && search.Text.Length>0){search.Text="";return true;}
            return base.ProcessCmdKey(ref msg,key);
        }
        void TogglePause() {
            paused=!paused;
            pause.Text=paused?"恢复刷新":"暂停刷新";
            timer.Enabled=!paused;
            probe.Enabled=!paused;
            DrawRows();
            if(!paused)RefreshRows(false);
        }
        static bool Contains(string value,string key) {
            return value!=null && value.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0;
        }
        void FilterRows() {
            string key=search.Text.Trim();
            rows=key=="" ? source : source.Where(r=>Contains(r.Process,key) || Contains(r.Target,key) ||
                Contains(r.Rule,key) || Contains(r.Exit,key) || Contains(r.Chain,key)).ToArray();
            DrawRows();
        }
        internal void Display(RouteReport report) {
            if(paused)return;
            note.Text=report.Note;
            for(int i=0;i<3;i++)checks[i].Text=report.Service[i];
            source=report.Rows;FilterRows();
        }
        async void RefreshRows(bool test) {
            if(paused || IsDisposed || engine==null)return;
            if(busy){requested|=test;return;}
            busy=true;
            if(test){probe.Enabled=false;probe.Text="检测中…";}
            try {
                var report=await Task.Run(delegate {
                    if(test)engine.CheckEndpointsNow();
                    return engine.Report();
                });
                if(IsDisposed || Disposing)return;
                Display(report);
            } catch(Exception) {
                if(!IsDisposed)summary.Text="读取连接失败，稍后自动刷新。";
            } finally {
                if(test && !IsDisposed){probe.Enabled=!paused;probe.Text="检测接口";}
                busy=false;
                if(requested){requested=false;RefreshRows(true);}
            }
        }
        void DrawRows() {
            int pages=Math.Max(1,(rows.Length+PageSize-1)/PageSize);
            page=Math.Max(0,Math.Min(page,pages-1));
            for(int i=0;i<PageSize;i++) {
                int n=page*PageSize+i;
                var r=n<rows.Length?rows[n]:null;
                SetCell(i,0,r==null?"":r.Process,null);
                SetCell(i,1,r==null?"":r.Target,null);
                SetCell(i,2,r==null?"":r.Rule,null);
                SetCell(i,3,r==null?"":r.Exit,r==null?"":r.Chain);
            }
            back.Enabled=page>0;forward.Enabled=page+1<pages;
            string count=rows.Length==0?(source.Length>0?"无匹配连接":"暂无活动连接"):
                rows.Length+(rows.Length==source.Length?"":" / "+source.Length)+" 个连接    ·    第 "+(page+1)+" / "+pages+" 页";
            summary.Text=count+"    ·    "+(paused?"已暂停刷新":"每 3 秒更新");
        }
        void SetCell(int row,int column,string text,string chain) {
            var label=cells[row,column];
            if(label.Text==text && label.AccessibleDescription==chain)return;
            label.Text=text;
            label.AccessibleDescription=chain;
            tips.SetToolTip(label,String.IsNullOrEmpty(chain)?text:text+"\r\n"+chain);
        }
        protected override void Dispose(bool disposing) {
            if(disposing){timer.Dispose();tips.Dispose();}
            base.Dispose(disposing);
        }
    }
}
