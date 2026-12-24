using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ProxyHub {
    sealed class HealthDialog : PanelWindow {
        readonly ServiceBook book;
        internal readonly Settings Result;
        readonly Button[] services=new Button[Services.Names.Length];
        readonly ComboBox[] policies=new ComboBox[Services.Names.Length];
        readonly TextBlock[] route=new TextBlock[Services.Names.Length],status=new TextBlock[Services.Names.Length];
        readonly TextBlock[] score=new TextBlock[3],probe=new TextBlock[3],rate=new TextBlock[3],state=new TextBlock[3];
        readonly Button[] good=new Button[3],bad=new Button[3];
        readonly TextBlock title=Heading(""),hint=Small("");
        readonly Button check;
        readonly TextBox recent;
        readonly DispatcherTimer timer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        int selected;
        bool showEvents;
        readonly StackPanel details;
        readonly Button history;

        internal HealthDialog(ServiceBook source,Settings settings,bool dark) : base("服务健康","\uE9D9",962,704,dark) {
            book=source;Result=settings.Copy();
            var list=Stack(Row(30,Small("服务  ·  点击查看",144),Small("新连接首选",170),Small("最近状态"),Small("选线策略",166)),Divider(2));
            for(int i=0;i<services.Length;i++) {
                int id=i;
                services[i]=new Button {Width=144,Content=Services.Names[i],HorizontalContentAlignment=HorizontalAlignment.Left};
                services[i].Click+=delegate {selected=id;showEvents=false;Refresh();};
                policies[i]=new ComboBox {Width=166,ItemsSource=Services.Policies,SelectedIndex=Result.ServiceModes[i]};
                AutomationProperties.SetName(policies[i],Services.Names[i]+" 选线策略");
                route[i]=Label("",170);status[i]=Small("");
                list.Children.Add(Row(45,services[i],route[i],status[i],policies[i]));
            }
            var logs=new CheckBox {Content="读取本机诊断信号",Width=178,IsChecked=Result.ServiceDiagnostics,
                ToolTip="仅分类新增诊断行。关闭后仍可手动反馈，不保存原文。"};
            check=ActionButton("检测此服务",120,delegate {book.StartCheck(selected,true);Refresh();});
            history=ActionButton("换线记录",106,delegate {showEvents=!showEvents;Refresh();});
            details=Stack(Row(30,Small("上游线路",146),Small("接口探测",150),Small("评分",48),Small("业务成功率",78),
                Small("业务反馈"),Small("标记该线路 · 立即生效",200)));
            for(int i=0;i<3;i++) {
                int index=i;
                probe[i]=Small("",150);score[i]=Label("",48);rate[i]=Label("",78);state[i]=Small("");
                good[i]=ActionButton("可用",74,delegate {Rate(index,Signal.Success);});
                bad[i]=ActionButton("不可用",114,delegate {Rate(index,Signal.Models);});
                bad[i].ToolTip="当前服务在此线路不可用。自动与优先策略仅对新连接换线。";
                AutomationProperties.SetName(good[i],Settings.Labels[i]+" 可用");
                AutomationProperties.SetName(bad[i],Settings.Labels[i]+" 不可用");
                details.Children.Add(Row(46,Label(Settings.Labels[i]+"  ·  "+settings.Ports[i],146),
                    probe[i],score[i],rate[i],state[i],good[i],bad[i]));
            }
            recent=Field("服务换线记录","",168,true);
            Layout(Stack(Card(292,list),new Border {Height=12},
                Card(248,Row(46,title,check,history),details,recent)),logs,hint,
                ActionButton("关闭",88,Close),ActionButton("保存策略",116,delegate {
                    for(int i=0;i<policies.Length;i++)Result.ServiceModes[i]=policies[i].SelectedIndex;
                    Result.ServiceDiagnostics=logs.IsChecked==true;
                    DialogResult=true;
                },true));
            timer.Tick+=delegate {Refresh();};
            Loaded+=delegate {timer.Start();};
            Closed+=delegate {timer.Stop();};
            Refresh();
        }
        void Rate(int index,Signal result) {
            book.Feedback(selected,index,result);
            book.QueueFlush();
            Refresh();
        }
        void Refresh() {
            var now=DateTime.UtcNow;
            for(int i=0;i<services.Length;i++) {
                var view=book.View(i);
                bool enabled=Result.Managed(i);
                int n=view.Active;
                services[i].Tag=i==selected?"active":null;
                route[i].Text=!enabled?(Result.Mode==0?"按原规则":"未启用"):n<0?"全部冷却":
                    Settings.Labels[n]+"   ·   "+Result.Ports[n];
                route[i].SetResourceReference(TextBlock.ForegroundProperty,!enabled?"Muted":n<0?"Warning":"Ink");
                status[i].Text=enabled?view.Note:"服务选线未接管";
                status[i].ToolTip=status[i].Text;
                if(i!=selected)continue;
                title.Text=showEvents?"近期换线与反馈":Services.Names[i]+"   /   线路详情";
                check.IsEnabled=enabled && !view.Busy && view.RetryIn==0;
                check.Content=view.Busy?"检测中…":view.RetryIn>0?view.RetryIn+" 秒后可测":"检测此服务";
                check.Visibility=showEvents?Visibility.Collapsed:Visibility.Visible;
                for(int line=0;line<3;line++) {
                    var row=view.Lanes[line];
                    probe[line].ToolTip="最近建连 "+(row.Latency==0?"待测":row.Latency+" ms");
                    rate[line].ToolTip="近期有效反馈   成功 "+row.Confirmed+" 次，失败 "+row.Rejected+" 次";
                    probe[line].Text=row.Probe+(row.Response>0 && row.Probe!="待检测"?" · "+row.Response+" ms":"");
                    score[line].Text=row.Updated==0?"—":row.Score.ToString();
                    rate[line].Text=row.Rate;
                    state[line].Text=row.Detail(now);state[line].ToolTip=state[line].Text;
                    state[line].SetResourceReference(TextBlock.ForegroundProperty,row.Cooling(now)?"Warning":row.Last==Signal.Success?"Good":"Muted");
                    good[line].IsEnabled=enabled && (row.Last!=Signal.Success || row.Cooling(now));
                    bad[line].IsEnabled=enabled && !row.Cooling(now);
                }
            }
            details.Visibility=showEvents?Visibility.Collapsed:Visibility.Visible;
            recent.Visibility=showEvents?Visibility.Visible:Visibility.Collapsed;
            history.Content=showEvents?"线路详情":"换线记录";
            if(showEvents) {
                var items=book.Events();
                string content=items.Length==0?"暂无换线或反馈记录。":String.Join("\r\n",items);
                if(content!=recent.Text)recent.Text=content;
            }
            hint.Text=book.Issue??(Result.Mode!=0?"切回智能分流后，服务策略才会生效。":"接口可达不代表模型可用。换线只影响新连接，已发送的请求不会重试。");
            hint.ToolTip=hint.Text;
        }
    }
}
