using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Forms=System.Windows.Forms;

namespace ProxyHub {
    // One WPF visual tree owns the whole dashboard, including its background.
    // Only the WinForms shell handles the tray, native window lifecycle and dialogs.
    sealed class Dashboard : ElementHost {
        internal const int DesignWidth=1032,DesignHeight=696;
        internal readonly Grid Root;
        internal readonly Button[] Modes=new Button[5],Locks=new Button[3],Launch=new Button[3];
        internal readonly TextBlock[] Protocol=new TextBlock[3];
        readonly TextBlock[] latency=new TextBlock[3],role=new TextBlock[3];
        readonly Border[] badge=new Border[3];
        readonly StackPanel[] bars=new StackPanel[3];
        readonly TrafficChart chart=new TrafficChart();
        internal int SampleCount {get{return chart.Count;}}
        internal Action<int> PickPreferred;
        internal Action Drag, SystemMenu;
        internal T Part<T>(string name) where T:FrameworkElement {
            return (T)Root.FindName(name);
        }
        internal TextBlock TextPart(string name) {return Part<TextBlock>(name);}
        internal Button ActionPart(string name) {return Part<Button>(name);}
        internal Button Bind(string name,Action action) {
            var button=ActionPart(name);
            button.Click+=delegate {action();};
            return button;
        }
        internal Dashboard() {
            Dock=Forms.DockStyle.Fill;
            using(var stream=typeof(Dashboard).Assembly.GetManifestResourceStream("dashboard.xaml"))
                Root=(Grid)XamlReader.Load(stream);
            Part<Border>("Plot").Child=chart;
            MakeModes();
            MakeLanes();
            foreach(string name in new[]{"Brand","Header"}) {
                var header=Part<FrameworkElement>(name);
                header.MouseLeftButtonDown+=(sender,e)=>{
                    if(e.Handled || System.Windows.Input.Mouse.Captured!=null)return;
                    if(Drag!=null)Drag();
                    e.Handled=true;
                };
                header.MouseRightButtonUp+=delegate {if(SystemMenu!=null)SystemMenu();};
            }
            Bind("Preferred",PreferredMenu);
            Reset();
            Palette(true);
            Child=Root;
        }
        internal void Palette(bool dark) {
            var colors=dark?ThemePalette.Night:ThemePalette.Day;
            var theme=colors.Resources();
            // Swap the resource set once on the UI thread. No per-control
            // redraws or native style changes occur while a theme is in flight.
            var dictionaries=Root.Resources.MergedDictionaries;
            if(dictionaries.Count==0)dictionaries.Add(theme);else dictionaries[0]=theme;
            BackColor=colors["Base"];
            TextPart("ThemeIcon").Text=dark?"\uE706":"\uE708";
            Describe(ActionPart("Theme"),dark?"切换到浅色主题":"切换到深色主题");
            chart.SetColors((Brush)Root.FindResource("Accent"),(Brush)Root.FindResource("UploadLine"),(Brush)Root.FindResource("Edge"));
        }
        internal static void Describe(Button button,string text) {
            AutomationProperties.SetName(button,text);button.ToolTip=text;
        }
        internal void Write(string name,string value) {
            var text=TextPart(name);
            if(text.Text==value)return;
            text.Text=value;text.ToolTip=value;
        }
        internal void ColorText(string name,string color) {
            TextPart(name).SetResourceReference(TextBlock.ForegroundProperty,color);
        }
        internal void Status(string text,string tone,string system) {
            Write("Status",text);ColorText("Status",tone);
            Part<Ellipse>("StatusDot").SetResourceReference(Shape.FillProperty,tone);
            Part<Border>("StatusBox").SetResourceReference(Border.BackgroundProperty,tone=="Good"?"GoodWash":"Soft");
            Write("System",system);
        }
        internal void Footer(string text) {
            bool ag=text.StartsWith("Antigravity ",StringComparison.Ordinal);
            Write("RoutingLabel",ag?"Antigravity":"分流状态");
            Write("Footer",ag?text.Substring(11).Trim():text);
        }
        void MakeModes() {
            var modes=Part<StackPanel>("Modes");
            string[] icons={"\uE8AB","\uE945","\uE895","\uE9E9","\uE72E"};
            for(int i=0;i<5;i++) {
                var row=new StackPanel{Orientation=Orientation.Horizontal};
                row.Children.Add(new TextBlock{Style=(Style)Root.FindResource("Icon"),Text=icons[i],Width=22,Margin=new Thickness(0,0,13,0)});
                row.Children.Add(new TextBlock{Text=Settings.Modes[i],VerticalAlignment=VerticalAlignment.Center});
                var button=new Button{Content=row,Height=42,FontSize=14,HorizontalContentAlignment=HorizontalAlignment.Left,
                    Margin=new Thickness(0,0,0,6),Padding=new Thickness(11,0,0,0)};
                AutomationProperties.SetName(button,Settings.Modes[i]);
                modes.Children.Add(button);Modes[i]=button;
            }
        }
        static T Named<T>(FrameworkElement row,string key) where T:FrameworkElement {
            return (T)LogicalTreeHelper.FindLogicalNode(row,key);
        }
        void MakeLanes() {
            var clients=Part<StackPanel>("Clients");
            string[] icons={"Ghost","Bolt","Vee"};
            string[] geometry={
                "M2,19 L2,10 C2,-1 18,-1 18,10 L18,19 14,16 10,19 6,16 Z M7,9 L7,11 M13,9 L13,11",
                "M12,1 L3,12 10,12 9,20 18,8 11,8 Z",
                "M1,3 L10,18 19,3 M6,3 L10,10 14,3"};
            for(int i=0;i<3;i++) {
                var row=(Grid)((DataTemplate)Root.FindResource("Lane")).LoadContent();
                clients.Children.Add(row);
                Named<Border>(row,"Tile").SetResourceReference(Border.BackgroundProperty,icons[i]+"Wash");
                var path=Named<Path>(row,"Mark");
                path.SetResourceReference(Shape.StrokeProperty,icons[i]);path.Data=Geometry.Parse(geometry[i]);
                Named<TextBlock>(row,"Client").Text=Settings.Labels[i];
                Protocol[i]=Named<TextBlock>(row,"Protocol");
                latency[i]=Named<TextBlock>(row,"Latency");role[i]=Named<TextBlock>(row,"Role");
                badge[i]=Named<Border>(row,"Badge");bars[i]=Named<StackPanel>(row,"Bars");
                Locks[i]=Named<Button>(row,"Lock");Launch[i]=Named<Button>(row,"Launch");
                Describe(Locks[i],"锁定 "+Settings.Labels[i]);Describe(Launch[i],"打开 "+Settings.Labels[i]);
                Lane(i,"等待测速",0,"Muted","—",false);
            }
        }
        internal void Lane(int i,string text,int strength,string tone,string use,bool primary) {
            if(latency[i].Text!=text || (string)latency[i].Tag!=tone) {
                latency[i].Text=text;latency[i].Tag=tone;
                latency[i].SetResourceReference(TextBlock.ForegroundProperty,tone);
                for(int n=0;n<3;n++)((Border)bars[i].Children[n]).SetResourceReference(Border.BackgroundProperty,n<strength?tone:"Off");
            }
            if(role[i].Text==use && Object.Equals(role[i].Tag,primary))return;
            role[i].Text=use;role[i].Tag=primary;
            role[i].SetResourceReference(TextBlock.ForegroundProperty,primary?"Accent":"Muted");
            badge[i].SetResourceReference(Border.BackgroundProperty,primary?"Wash":"Soft");
        }
        void PreferredMenu() {
            var menu=new ContextMenu{PlacementTarget=ActionPart("Preferred"),Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            menu.Resources.MergedDictionaries.Add(Root.Resources.MergedDictionaries[0]);
            menu.Template=(ControlTemplate)Root.FindResource("ChoiceMenu");
            menu.MinWidth=156;
            for(int i=0;i<3;i++) {
                int index=i;
                var item=new MenuItem{Header=Settings.Labels[i],IsChecked=TextPart("PreferredName").Text==Settings.Labels[i]};
                item.Template=(ControlTemplate)Root.FindResource("Choice");
                item.Click+=delegate {if(PickPreferred!=null)PickPreferred(index);};menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }
        internal void Reset() {
            chart.Reset();Write("Available","等待测速");Write("Connections","连接数 —");
            SetRate("Download","—","");SetRate("Upload","—","");
        }
        void SetRate(string slot,string text,string total) {
            int split=text.IndexOf(' ');
            Write(slot,split<0?text:text.Substring(0,split));
            Write(slot+"Unit",split<0?"":text.Substring(split+1));
            Write(slot+"Total",total);
        }
        internal void Sample(int healthy,int connections,long up,long down,string sent,string received,string totalUp,string totalDown) {
            Write("Available",healthy+" / 3 可用");Write("Connections",connections+" 个连接");
            SetRate("Download",received,totalDown);SetRate("Upload",sent,totalUp);
            if(up>=0 && down>=0)chart.Push(up,down);
        }
    }

    sealed class TrafficChart : FrameworkElement {
        const int Samples=30;
        readonly long[] up=new long[Samples], down=new long[Samples];
        int cursor;
        internal int Count {get;private set;}
        Brush download,upload,grid;
        internal void SetColors(Brush a,Brush b,Brush c) {download=a;upload=b;grid=c;InvalidateVisual();}
        internal void Reset() {cursor=0;Count=0;InvalidateVisual();}
        internal void Push(long u,long d) {
            up[cursor]=u;down[cursor]=d;cursor=(cursor+1)%Samples;
            Count=Math.Min(Samples,Count+1);InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc) {
            double w=ActualWidth,h=ActualHeight;
            if(w<8 || h<8 || grid==null)return;
            var guide=new Pen(grid,1){DashStyle=new DashStyle(new double[]{3,4},0)};
            for(int i=0;i<3;i++)dc.DrawLine(guide,new Point(0,3+(h-6)*i/2),new Point(w,3+(h-6)*i/2));
            if(Count==0)return;
            long peak=1;
            for(int i=0;i<Count;i++)peak=Math.Max(peak,Math.Max(up[i],down[i]));
            Trace(dc,down,download,peak,w,h);
            Trace(dc,up,upload,peak,w,h);
        }
        void Trace(DrawingContext dc,long[] values,Brush stroke,long peak,double w,double h) {
            var path=new StreamGeometry();
            Point last=new Point();
            double step=(w-8)/(Samples-1);
            using(var ctx=path.Open()) {
                for(int i=0;i<Count;i++) {
                    double value=values[(cursor+Samples-Count+i)%Samples]/(double)peak;
                    Point p=new Point(4+(Samples-Count+i)*step,h-4-value*(h-9));
                    if(i==0)ctx.BeginFigure(p,true,false);
                    else ctx.BezierTo(new Point(last.X+step*.42,last.Y),new Point(p.X-step*.42,p.Y),p,true,true);
                    last=p;
                }
                ctx.LineTo(new Point(last.X,h),false,false);
                ctx.LineTo(new Point(4+(Samples-Count)*step,h),false,false);
            }
            path.Freeze();
            var c=((SolidColorBrush)stroke).Color;
            var wash=new LinearGradientBrush(Color.FromArgb(61,c.R,c.G,c.B),Color.FromArgb(0,c.R,c.G,c.B),90);
            dc.DrawGeometry(wash,new Pen(stroke,2),path);
            dc.DrawEllipse(stroke,null,last,3,3);
        }
    }
}
