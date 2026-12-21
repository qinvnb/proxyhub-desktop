using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ProxyHub {
    sealed class RouteDialog : PanelWindow {
        const int PageSize=7;
        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};
        readonly TextBlock note,summary;
        readonly TextBox search;
        readonly TextBlock[] checks=new TextBlock[3];
        readonly TextBlock[,] cells=new TextBlock[PageSize,4];
        readonly Button pause,back,forward,probe;
        readonly Engine engine;
        RouteRow[] source=new RouteRow[0],rows=new RouteRow[0];
        int page;
        bool busy,paused,requested;
        internal RouteDialog(Engine engine,Settings cfg,bool dark) : base("分流诊断","\uE9D2",962,696,dark) {
            this.engine=engine;
            note=Label("正在读取专用线路…");
            note.FontWeight=FontWeights.SemiBold;
            probe=ActionButton("检测接口",116,delegate {RefreshRows(true);});
            var lines=new StackPanel();
            for(int i=0;i<3;i++) {
                checks[i]=Label("",double.NaN,"Secondary");
                lines.Children.Add(Row(28,Label(Settings.Labels[i],132),Small(cfg.Ports[i].ToString(),70),checks[i]));
            }
            search=Field("筛选应用、域名、规则或端口","");search.Width=316;
            search.ToolTip="筛选应用、域名、规则或端口  Ctrl+F";
            var clear=ActionButton("清空",76,delegate {search.Clear();search.Focus();});
            pause=ActionButton("暂停刷新",108,TogglePause);
            var table=new StackPanel();
            for(int i=0;i<PageSize;i++) {
                cells[i,0]=Label("",164);cells[i,1]=Label("",296);cells[i,2]=Label("",188);
                cells[i,3]=Label("",double.NaN,"Good");
                cells[i,3].FontWeight=FontWeights.SemiBold;
                table.Children.Add(Row(32,cells[i,0],cells[i,1],cells[i,2],cells[i,3]));
            }
            summary=Small("等待连接…");
            back=ActionButton("上一页",98,delegate {page--;DrawRows();});
            forward=ActionButton("下一页",98,delegate {page++;DrawRows();});
            Layout(Stack(
                Card(188,Row(42,note,probe),lines,Row(32,Small("TLS 正常表示能建立安全连接。模型是否完成回复，请以实际对话为准。"))),
                new Border {Height=14},
                Card(338,Row(46,Heading("活动连接"),Small("筛选",30),search,clear,pause),
                    Row(32,Small("应用",164),Small("目标地址",296),Small("匹配规则",188),Small("实际出口")),Divider(2),table)),
                summary,back,forward,ActionButton("关闭",110,Close,true));
            search.TextChanged+=delegate {page=0;FilterRows();};
            DrawRows();
            timer.Tick+=delegate {RefreshRows(false);};
            Loaded+=delegate {timer.IsEnabled=!paused;RefreshRows(false);};
            Closed+=delegate {timer.Stop();};
        }
        protected override void OnPreviewKeyDown(KeyEventArgs e) {
            if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) {
                search.Focus();search.SelectAll();e.Handled=true;
            } else if(e.Key==Key.Escape && search.Text.Length>0) {
                search.Clear();e.Handled=true;
            }
            base.OnPreviewKeyDown(e);
        }
        void TogglePause() {
            paused=!paused;
            pause.Content=paused?"恢复刷新":"暂停刷新";
            timer.IsEnabled=!paused;
            probe.IsEnabled=!paused;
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
            note.Text=report.Note;note.ToolTip=report.Note;
            for(int i=0;i<3;i++)checks[i].ToolTip=checks[i].Text=report.Service[i];
            source=report.Rows;FilterRows();
        }
        async void RefreshRows(bool test) {
            if(paused || IsClosed || engine==null)return;
            if(busy){requested|=test;return;}
            busy=true;
            if(test){probe.IsEnabled=false;probe.Content="检测中…";}
            try {
                var report=await Task.Run(delegate {
                    if(test)engine.CheckEndpointsNow();
                    return engine.Report();
                });
                if(IsClosed)return;
                Display(report);
            } catch(Exception) {
                if(!IsClosed)summary.Text="读取连接失败，稍后自动刷新。";
            } finally {
                if(test && !IsClosed){probe.IsEnabled=!paused;probe.Content="检测接口";}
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
            back.IsEnabled=page>0;forward.IsEnabled=page+1<pages;
            string count=rows.Length==0?(source.Length>0?"无匹配连接":"暂无活动连接"):
                rows.Length+(rows.Length==source.Length?"":" / "+source.Length)+" 个连接    ·    第 "+(page+1)+" / "+pages+" 页";
            summary.Text=count+"    ·    "+(paused?"已暂停刷新":"每 3 秒更新");
        }
        void SetCell(int row,int column,string text,string chain) {
            var label=cells[row,column];
            chain=chain??"";
            if(label.Text==text && AutomationProperties.GetHelpText(label)==chain)return;
            label.Text=text;
            AutomationProperties.SetHelpText(label,chain);
            label.ToolTip=String.IsNullOrEmpty(chain)?text:text+"\r\n"+chain;
        }
    }
}
