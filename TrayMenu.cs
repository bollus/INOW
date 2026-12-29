using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Inow;

internal sealed record MenuAction(string Text, string Symbol, Action? Execute = null, MenuAction[]? Children = null,
    Func<Task<MenuAction[]>>? Load = null, bool Checked = false, bool Separate = false, bool Destructive = false);

// The tray and the sheet use the same drill-down menu, including asynchronous device discovery.
public sealed class ActionList : Grid
{
    readonly Stack<(string title, MenuAction[] items, int selection)> previous = new();
    readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBlock title = new() { FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(47,0,47,0) };
    readonly Button back = new() { HorizontalAlignment = HorizontalAlignment.Left, Content = "\uE72B", ToolTip = "返回" };
    readonly TextBlock status = new() { Margin = new Thickness(12,3,12,8), TextAlignment = TextAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis };
    readonly StackPanel list = new();
    readonly List<Button> choices = new();
    MenuAction[] current = [];
    int revision;
    readonly bool tray;
    internal Action? Dismiss;
    internal void SetStatus(string text)
    {
        const string ready = "已订阅 · 等待新通知";
        status.Text = tray && text.StartsWith(ready + " · ", StringComparison.Ordinal) ? ready : text;
        status.ToolTip = text;
    }
    public ActionList() : this(false) { }
    internal ActionList(bool isTray)
    {
        tray = isTray;
        var main = new DockPanel();
        title.SetResourceReference(TextBlock.FontSizeProperty, tray ? "LabelSize" : "HeadlineSize");
        status.SetResourceReference(StyleProperty, "Small");
        var header = new Grid { Height = tray ? 29 : 44 };
        back.SetResourceReference(StyleProperty, tray ? "TrayCommand" : "Circle");
        header.Children.Add(back);
        header.Children.Add(title);
        DockPanel.SetDock(header,Dock.Top);
        main.Children.Add(header);
        if (tray) {
            back.Width = back.Height = 26;
            back.SetResourceReference(Control.FontFamilyProperty, "Symbols");
            status.Margin = new Thickness(62,0,9,0);
            status.TextAlignment = TextAlignment.Right;
            status.VerticalAlignment = VerticalAlignment.Center;
            status.SetResourceReference(TextBlock.FontSizeProperty, "CaptionSize");
            header.Children.Add(status);
            var divider = Divider();
            DockPanel.SetDock(divider, Dock.Top);
            main.Children.Add(divider);
        } else {
            DockPanel.SetDock(status,Dock.Top);
            main.Children.Add(status);
        }
        scroll.Content = list;
        main.Children.Add(scroll);
        Children.Add(main);
        back.Click += (_,_) => Back();
        PreviewKeyDown += Navigate;
        Unloaded += (_,_) => revision++;
    }
    Border Divider()
    {
        var line = new Border { Margin = tray ? new Thickness(7,2,7,2) : new Thickness(12,4,12,4), Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "Divider");
        return line;
    }
    internal void Start(MenuAction[] root, string state)
    {
        previous.Clear();
        SetStatus(state);
        Display(tray ? "INOW" : "设备与更多操作", root);
    }
    internal void Back()
    {
        revision++;
        if (!previous.TryPop(out var page)) { Dismiss?.Invoke(); return; }
        Display(page.title,page.items,true,page.selection);
    }
    internal async Task Choose(int index)
    {
        if (index < 0 || index >= current.Length) return;
        var item = current[index];
        if (item.Children != null || item.Load != null) {
            previous.Push((title.Text,current,index));
            Display(item.Text,item.Children ?? [new("正在查找…","\uE895")],false);
            if (item.Load != null) {
                int load = revision;
                var results = await item.Load();
                if (load == revision && IsVisible) Display(item.Text,results);
            }
        } else if (item.Execute != null) {
            Dismiss?.Invoke();
            item.Execute();
        }
    }
    void Navigate(object sender, KeyEventArgs e)
    {
        int i = choices.FindIndex(b => b.IsKeyboardFocused);
        if (e.Key is Key.Left or Key.Escape) { e.Handled = true; Back(); }
        else if (e.Key == Key.Right && i >= 0 && (current[i].Load != null || current[i].Children != null)) {
            e.Handled = true;
            _ = Choose(i);
        } else if (e.Key is Key.Down or Key.Up && choices.Count != 0) {
            e.Handled = true;
            int n = e.Key == Key.Down ? 1 : -1;
            choices[(i+n+choices.Count)%choices.Count].Focus();
        }
    }
    void Display(string label, MenuAction[] items, bool? reverse = null, int focus = -1)
    {
        revision++;
        current = items;
        title.Text = label;
        back.Visibility = !tray || previous.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        status.Visibility = previous.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (tray) {
            title.HorizontalAlignment = previous.Count == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            title.Margin = previous.Count == 0 ? new Thickness(9,0,0,0) : new Thickness(28,0,28,0);
        }
        scroll.Margin = new Thickness(0, !tray && previous.Count > 0 ? 16 : 0, 0, 0);
        choices.Clear();
        list.Children.Clear();
        for (int i=0;i<items.Length;i++) {
            int index = i;
            var item = items[i];
            if (item.Separate) list.Children.Add(Divider());
            var line = new DockPanel();
            if (!tray || item.Symbol.Length > 0) {
                var icon = new TextBlock { Text = item.Symbol, Width = tray ? 24 : 31, FontSize = tray ? 14 : 17,
                    VerticalAlignment = VerticalAlignment.Center };
                icon.SetResourceReference(TextBlock.FontFamilyProperty, "Symbols");
                line.Children.Add(icon);
            }
            if (item.Checked || item.Children != null || item.Load != null) {
                var trailing = new TextBlock { Text = item.Checked ? "\uE73E" : "\uE76C", Margin = new Thickness(5,0,0,0),
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = (item.Checked ? 17 : 13) - (tray ? 3 : 0) };
                trailing.SetResourceReference(TextBlock.FontFamilyProperty, "Symbols");
                trailing.SetResourceReference(TextBlock.ForegroundProperty, item.Checked ? "Blue" : "Secondary");
                DockPanel.SetDock(trailing,Dock.Right);
                line.Children.Add(trailing);
            }
            var labelText = new TextBlock { Text = item.Text, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center };
            labelText.SetResourceReference(TextBlock.FontSizeProperty, tray ? "LabelSize" : "BodySize");
            line.Children.Add(labelText);
            double inset = tray ? 9 : 12;
            var b = new Button { Content = line, Height = tray ? 27 : 48, Padding = new Thickness(inset,0,inset,0),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsEnabled = item.Execute != null || item.Children != null || item.Load != null };
            if (tray) b.SetResourceReference(StyleProperty, "TrayCommand");
            System.Windows.Automation.AutomationProperties.SetName(b,item.Text);
            if (item.Destructive) b.SetResourceReference(Control.ForegroundProperty, "DangerInk");
            b.Click += async (_,_) => await Choose(index);
            choices.Add(b);
            list.Children.Add(b);
        }
        scroll.ScrollToTop();
        if (!tray && reverse is bool backNavigation) Motion.Navigate(list, backNavigation);
        if (focus >= 0 && focus < choices.Count) choices[focus].Focus();
        else if (back.IsVisible) back.Focus();
    }
}

internal sealed class TrayMenu : Window
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    internal const int MenuWidth = 260; // 240 for the menu and 10 per side for the shadow.
    internal readonly ActionList Actions = new(true) { Margin = new Thickness(5) };
    internal readonly Grid Surface = new() { Margin = new Thickness(10) };
    System.Drawing.Point anchor;
    bool anchored;
    public TrayMenu(MenuAction[] items, string state)
    {
        Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/INOW;component/Controls.xaml") };
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Transparent;
        SetResourceReference(StyleProperty, "WindowText");
        Width = MenuWidth;
        UseLayoutRounding = true;
        SizeToContent = SizeToContent.Height;
        // Only the area outside the rounded menu is transparent.
        var panel = new ContinuousBorder {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
            Effect = (System.Windows.Media.Effects.Effect)FindResource("Float")
        };
        panel.SetResourceReference(Border.BackgroundProperty, "TrayFill");
        panel.SetResourceReference(Border.BorderBrushProperty, "TrayLine");
        Surface.Children.Add(panel);
        Surface.Children.Add(Actions);
        Content = Surface;
        Actions.Dismiss = Close;
        Actions.Start(items,state);
        Deactivated += (_,_) => { if (anchored && IsVisible) Close(); };
        SizeChanged += (_,_) => { if (anchored) Place(); };
        PreviewKeyDown += (_,e) => { if (e.Key == Key.Escape) { e.Handled = true; Actions.Back(); } };
    }
    public void UpdateStatus(string state) => Actions.SetStatus(state);
    void Place()
    {
        var rect = Forms.Screen.FromPoint(anchor).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Ceiling(ActualWidth*dpi.DpiScaleX), h = (int)Math.Ceiling(ActualHeight*dpi.DpiScaleY);
        var location = Position(rect,anchor,w,h);
        SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,location.X,location.Y,0,0,0x15);
    }
    internal static System.Drawing.Point Position(System.Drawing.Rectangle rect, System.Drawing.Point point, int w, int h)
    {
        int x = Math.Max(rect.Left, Math.Min(point.X-w/2, rect.Right-w));
        int y = point.Y-h >= rect.Top ? Math.Min(point.Y-h+6,rect.Bottom-h) : Math.Min(rect.Bottom-h,point.Y);
        return new(x,Math.Max(rect.Top,y));
    }
    public void OpenAtCursor()
    {
        anchor = Forms.Cursor.Position;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        SetWindowPos(handle,IntPtr.Zero,anchor.X,anchor.Y,0,0,0x15);
        MaxHeight = Forms.Screen.FromPoint(anchor).WorkingArea.Height / VisualTreeHelper.GetDpi(this).DpiScaleY;
        anchored = true;
        Show();
        Place();
        SetForegroundWindow(handle);
        Activate();
    }
}
