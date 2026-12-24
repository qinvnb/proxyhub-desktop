using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ProxyHub {
    sealed class Options : PanelWindow {
        internal readonly Settings Result;
        internal readonly TextBox Rules;
        internal readonly NumberField Entry;
        static ComboBox Pick(string label,string[] choices,int index,int width) {
            var box=new ComboBox {ItemsSource=choices,SelectedIndex=index,Width=width};
            AutomationProperties.SetName(box,label);
            return box;
        }
        internal Options(Settings source,bool dark=true) : base("设置","\uE713",944,660,dark) {
            Result=source.Copy();
            Entry=new NumberField("统一入口端口",source.Port) {Width=105};
            var ports=new NumberField[3];
            var protocols=new ComboBox[3];
            var clients=new StackPanel();
            for(int i=0;i<3;i++) {
                string name=Settings.Labels[i];
                ports[i]=new NumberField(name+" 端口",source.Ports[i]) {Width=105};
                protocols[i]=Pick(name+" 上游协议",new[]{"http","socks5"},source.Protocols[i]=="http"?0:1,105);
                clients.Children.Add(Row(41,Label(name),ports[i],protocols[i]));
            }
            var url=Field("测速地址",source.TestUrl);
            var interval=new NumberField("测速间隔（秒）",source.Interval,15,3600) {Width=105};
            var timeout=new NumberField("直连超时（毫秒）",source.DirectTimeout,500,5000) {Width=105};
            var left=Stack(
                Card(278,Row(44,Heading("本机端口")),Row(44,Label("统一入口"),Entry,Small("仅本机",105)),
                    Divider(5),Row(28,Small("客户端"),Small("端口",105),Small("上游协议",105)),clients),
                new Border {Height=14},
                Card(216,Row(38,Heading("测速与直连")),Row(46,Label("测速地址",65),url),
                    Row(48,Label("测速间隔（秒）"),interval),Row(48,Label("直连超时（毫秒）"),timeout)));
            left.Width=394;
            Rules=Field("智能分流规则",source.Rules,204);
            var reset=ActionButton("恢复默认规则",122,delegate {Rules.Text=new Settings().Rules;});
            var watch=new CheckBox {Content="Antigravity 专用组",IsChecked=source.WatchAntigravity,FontWeight=FontWeights.SemiBold};
            var ag=Pick("Antigravity 首选线路",Settings.Labels,source.AgPreferred,140);
            watch.IsEnabled=ag.IsEnabled=!source.Managed(Services.Ag);
            var right=Stack(
                Card(350,Row(44,Heading("智能分流规则"),reset),new Border {Height=6},Rules,
                    Row(70,Hint("按行从上到下匹配，域名或 @程序.exe 后加空格和目标。\n目标可选 Phantom、Clash、v2rayN、Fast、Balance、DIRECT、\nREJECT 或 Antigravity 专用组。"))),
                new Border {Height=14},
                Card(144,Row(44,watch,Small("首选",32),ag),Divider(),
                    Row(54,Hint(source.Managed(Services.Ag)?"当前由「服务健康」管理选线。选择「按原规则」可恢复专用组。\n分流规则中指向专用组的接口也会随服务切换。":"开启后检测专用组的接口，并在本机检查新增日志中的地区错误。\n切换线路后，请重新发送失败的消息。"))));
            var save=ActionButton("应用设置",124,delegate {
                Result.Port=Entry.Value;Result.Interval=interval.Value;Result.DirectTimeout=timeout.Value;
                Result.TestUrl=url.Text.Trim();Result.Rules=Rules.Text;
                Result.WatchAntigravity=watch.IsChecked==true;Result.AgPreferred=ag.SelectedIndex;
                for(int i=0;i<3;i++){Result.Ports[i]=ports[i].Value;Result.Protocols[i]=(string)protocols[i].SelectedItem;}
                try {Result.Config();}
                catch(Exception ex){Warn(ex.Message);return;}
                DialogResult=true;
            },true);
            Layout(Row(508,left,right),Small("直连使用本机 DNS，目标可看到本机出口 IP。"),ActionButton("取消",92,Close),save);
        }
    }

    sealed class FailoverDialog : PanelWindow {
        readonly Engine engine;
        readonly TextBox circuitBox,eventBox;
        internal FailoverDialog(Engine eng,bool dark=true) : base("换线与熔断详情","\uE895",736,546,dark) {
            engine=eng;
            circuitBox=Field("当前熔断","",94,true);
            eventBox=Field("最近自动换线记录","",134,true);
            Layout(Stack(Card(164,Row(40,Heading("当前熔断")),circuitBox),
                new Border {Height=14},
                Card(212,Row(42,Heading("最近自动换线记录"),Small("最多 50 条",72)),eventBox)),
                ActionButton("刷新",90,RefreshData),ActionButton("清除全部熔断",138,delegate {
                    if(engine!=null && engine.Smart!=null)engine.Smart.ResetCircuits();
                    RefreshData();
                }),new Border(),ActionButton("关闭",104,Close,true));
            RefreshData();
        }
        void RefreshData() {
            if(engine==null || engine.Smart==null) {
                circuitBox.Text="代理核心尚未启动。";
                eventBox.Text="暂无记录。";
                return;
            }
            var circuits=engine.Smart.SnapshotCircuits();
            if(circuits.Count==0) {
                circuitBox.Text="当前没有处于冷却期的域名线路。";
            } else {
                var lines=new string[circuits.Count];
                for(int i=0;i<circuits.Count;i++) {
                    var c=circuits[i];
                    lines[i]=String.Format("{0,-32} {1,-12} 第 {2} 次熔断    剩余 {3}s",
                        c.Host,Settings.Labels[c.UpstreamIndex],c.Strikes,c.RemainingSeconds);
                }
                circuitBox.Text=String.Join("\r\n",lines);
            }
            var events=engine.Smart.SnapshotEvents();
            if(events.Count==0) {
                eventBox.Text="本次运行尚未发生故障自动换线。";
            } else {
                var lines=new string[events.Count];
                for(int i=0;i<events.Count;i++) {
                    var ev=events[i];
                    lines[i]=String.Format("{0:HH:mm:ss}  {1,-28} {2} -> {3}  ({4})",
                        ev.Time,ev.Host,ev.From,ev.To,ev.Reason);
                }
                eventBox.Text=String.Join("\r\n",lines);
            }
        }
    }
}
