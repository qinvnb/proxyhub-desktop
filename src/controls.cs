using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ProxyHub {
    sealed class NumberField : Grid {
        internal readonly TextBox Input;
        readonly int min,max;
        int value;
        internal NumberField(string label,int initial,int minimum=1,int maximum=65535) {
            Height=34;
            min=minimum;max=maximum;
            Input=new TextBox {Padding=new Thickness(9,4,28,4)};
            AutomationProperties.SetName(Input,label);
            Value=initial;
            Input.LostKeyboardFocus+=delegate {Commit();};
            Input.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Up || e.Key==Key.Down)Step(e.Key==Key.Up?1:-1);
                else if(e.Key==Key.Enter)Commit();
                else return;
                e.Handled=true;
            };
            PreviewMouseWheel+=(s,e)=>{Step(Math.Sign(e.Delta));e.Handled=true;};
            Children.Add(Input);
            var arrows=new StackPanel {HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,2,0)};
            foreach(int step in new[]{1,-1}) {
                var icon=new TextBlock {Style=(Style)FindResource("Icon"),Text=step>0?"\uE70E":"\uE70D",FontSize=9};
                var button=new Button {Width=24,Height=16,Padding=new Thickness(0),Content=icon,Focusable=false};
                AutomationProperties.SetName(button,(step>0?"增加":"减少")+label);
                button.Click+=delegate {Step(step);};
                arrows.Children.Add(button);
            }
            Children.Add(arrows);
        }
        internal int Value {
            get {Commit();return value;}
            set {
                this.value=Math.Max(min,Math.Min(max,value));
                if(Input.Text!=this.value.ToString())Input.Text=this.value.ToString();
            }
        }
        void Commit() {
            int parsed;
            Value=int.TryParse(Input.Text,out parsed)?parsed:value;
        }
        void Step(int delta) {
            Value+=delta;
            Input.Focus();
            Input.CaretIndex=Input.Text.Length;
        }
        internal bool MatchesInput(int candidate) {
            int n;
            return int.TryParse(Input.Text,out n) && n==candidate;
        }
    }

    abstract class PanelWindow : Surface {
        readonly DockPanel body=new DockPanel();
        internal readonly Button Dismiss;
        protected PanelWindow(string title,string icon,int width,int height,bool dark)
            : base(Brand.Name+" · "+title,width,height) {
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ResizeMode=ResizeMode.NoResize;
            ShowInTaskbar=false;
            var mark=new Border {Width=34,Height=34,CornerRadius=new CornerRadius(10),Child=Glyph(icon)};
            mark.SetResourceReference(Border.BackgroundProperty,"Wash");
            ((TextBlock)mark.Child).SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            Dismiss=new Button {Content=Glyph("\uE8BB"),Style=(Style)FindResource("Tool")};
            Dashboard.Describe(Dismiss,"关闭");
            Dismiss.Click+=delegate {Close();};
            var heading=Heading(title);
            heading.FontSize=19;
            var header=Row(63,mark,heading,Small(Brand.Name,114),Dismiss);
            header.Margin=new Thickness(22,0,16,0);
            var bar=new Border {Child=header,BorderThickness=new Thickness(0,0,0,1)};
            bar.SetResourceReference(Border.BackgroundProperty,"Rail");
            bar.SetResourceReference(Border.BorderBrushProperty,"Edge");
            bar.MouseLeftButtonDown+=delegate {MoveFromHeader(false);};
            bar.MouseRightButtonUp+=delegate {MoveFromHeader(true);};
            DockPanel.SetDock(bar,Dock.Top);
            body.Children.Add(bar);
            body.SetResourceReference(Panel.BackgroundProperty,"Base");
            Mount(body);
            ApplyLook(dark);
        }
        protected void Layout(FrameworkElement content,params FrameworkElement[] actions) {
            var footer=Row(72,actions);
            footer.Margin=new Thickness(22,0,22,0);
            DockPanel.SetDock(footer,Dock.Bottom);
            body.Children.Add(footer);
            content.Margin=new Thickness(20,16,20,0);
            body.Children.Add(content);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if(!e.Handled && e.Key==Key.Escape){e.Handled=true;Close();}
        }
        static TextBlock Glyph(string glyph) {
            return new TextBlock {Text=glyph,Style=(Style)Application.Current.FindResource("Icon")};
        }
        protected static TextBlock Label(string text,double width=double.NaN,string tone="Ink") {
            var t=new TextBlock {Text=text,Width=width,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
            t.SetResourceReference(TextBlock.ForegroundProperty,tone);
            return t;
        }
        protected static TextBlock Small(string text,double width=double.NaN) {
            return new TextBlock {Text=text,Width=width,Style=(Style)Application.Current.FindResource("Small")};
        }
        protected static TextBlock Hint(string text) {
            var t=Small(text);
            t.TextWrapping=TextWrapping.Wrap;t.LineHeight=20;t.TextTrimming=TextTrimming.None;
            return t;
        }
        protected static TextBlock Heading(string text) {
            return new TextBlock {Text=text,Style=(Style)Application.Current.FindResource("Heading")};
        }
        protected static Button ActionButton(string title,int width,Action clicked,bool primary=false) {
            var b=new Button {Content=title,Width=width,Height=36};
            if(primary)b.Tag="primary";else b.Style=(Style)Application.Current.FindResource("SoftAction");
            b.Click+=delegate {clicked();};
            return b;
        }
        protected static TextBox Field(string label,string text,int height=34,bool readOnly=false) {
            var box=new TextBox {Text=text,Height=height,IsReadOnly=readOnly};
            AutomationProperties.SetName(box,label);
            if(height>34) {
                box.AcceptsReturn=true;box.VerticalContentAlignment=VerticalAlignment.Top;
                box.FontFamily=new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
                box.HorizontalScrollBarVisibility=box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                box.Padding=new Thickness(10,8,10,8);
            }
            return box;
        }
        protected static Grid Row(double height,params FrameworkElement[] items) {
            var grid=new Grid {Height=height};
            foreach(var item in items) {
                if(grid.Children.Count!=0)grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(12)});
                Grid.SetColumn(item,grid.ColumnDefinitions.Count);
                grid.ColumnDefinitions.Add(new ColumnDefinition {Width=double.IsNaN(item.Width)?new GridLength(1,GridUnitType.Star):GridLength.Auto});
                grid.Children.Add(item);
            }
            return grid;
        }
        protected static StackPanel Stack(params FrameworkElement[] items) {
            var panel=new StackPanel();
            foreach(var item in items)panel.Children.Add(item);
            return panel;
        }
        protected static Border Card(int height,params FrameworkElement[] items) {
            return new Border {Height=height,Style=(Style)Application.Current.FindResource("Panel"),
                Padding=new Thickness(18,12,18,12),Child=Stack(items)};
        }
        protected static Border Divider(int gap=6) {
            var line=new Border {Height=1,Margin=new Thickness(0,gap,0,gap)};
            line.SetResourceReference(Border.BackgroundProperty,"Edge");
            return line;
        }
    }
}
