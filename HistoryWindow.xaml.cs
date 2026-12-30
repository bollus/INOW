using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Inow;

internal partial class HistoryWindow : Window
{
    const double CornerRadius = 36;
    ZoomFrame? zoom;
    internal bool SuppressingZoomAnimation => zoom != null;
    readonly Action<bool> changeAuto;
    readonly Func<MenuAction[]> showMenu;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly HashSet<string> changed = new();
    List<HistoryEntry> data = new();
    bool rebuilding, closed, loading, dismissing;
    int reload;
    internal sealed record Source(string Key, string Label, int Count, NoticeBadge Badge);
    readonly Settings preferences;
    readonly Action<bool>? save;
    readonly Action? demo;
    readonly LoginStartup loginStartup;
    Action? afterStartupPrompt;
    bool settingsRequested;

    internal HistoryWindow(Action<bool> setAuto, Func<MenuAction[]> menu, Settings? settings = null,
        Action<bool>? saveSettings = null, Action? preview = null, LoginStartup? startup = null, SoftwareUpdates? updates = null)
    {
        changeAuto = setAuto;
        showMenu = menu;
        preferences = settings ?? new();
        save = saveSettings;
        demo = preview;
        loginStartup = startup ?? new LoginStartup();
        this.updates = updates ?? new(() => false, () => {});
        InitializeComponent();
        this.updates.Changed += RefreshUpdates;
        Closed += (_,_) => this.updates.Changed -= RefreshUpdates;
        RefreshUpdates();
        Rows.AddHandler(Button.ClickEvent, new RoutedEventHandler(ToggleGroup));
        DetailActions.Attach(DetailBody);
        Activated += (_,_) => { if (Options.IsVisible) ShowStartupState(loginStartup.Read()); };
        RefreshWallpaper();
        GlassTheme.Changed += RefreshWallpaper;
        Root.SizeChanged += (_,_) => UpdateCorners();
        WeChatBadge.Content = new NoticeBadge(new(0,"微信","","",4,"com.tencent.xin"));
        Commands.Dismiss = ShowOptions;
        Tint.Value = preferences.GlassTint;
        Tint.ValueChanged += (_,_) => GlassTheme.Apply((int)Tint.Value);
        Tint.LostMouseCapture += (_,_) => SaveTint();
        Tint.KeyUp += (_,_) => SaveTint();
        Closing += (_,_) => { zoom?.Dispose(); SaveTint(); };
        StateChanged += (_,_) => {
            if (WindowState == WindowState.Minimized) return;
            FinishTaskbarTransition();
            bool full = WindowState == WindowState.Maximized;
            UpdateCorners();
            Zoom.Content = full ? "\uE923" : "\uE922";
            Zoom.ToolTip = full ? "还原" : "最大化";
        };
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SetAuto();
        Capture.Saved += FileChanged;
        expiry.Tick += (_,_) => {
            if (!closed && !loading && recent.Count > 0 && recent[^1].Time < Cutoff) ApplyChanges();
        };
        Closed += (_,_) => expiry.Stop();
        timer.Tick += (_,_) => { timer.Stop(); if (!loading) ApplyChanges(); };
        Loaded += async (_,_) => await LoadRecords();
        Closed += (_,_) => { closed = true; GlassTheme.Changed -= RefreshWallpaper; Capture.Saved -= FileChanged; timer.Stop(); };
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetStyle(IntPtr hwnd, int index, int style);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    const int GWL_STYLE = -16, WS_CAPTION = 0x00C00000;
    bool taskbarCaption;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        source.AddHook(WindowCommand);
    }

    void BeginTaskbarTransition(IntPtr hwnd)
    {
        // DWM checks WS_CAPTION for both directions. WindowChrome continues to
        // draw the entire client area, including our own title bar.
        if (taskbarCaption || !SystemParameters.MinimizeAnimation || !SystemParameters.ClientAreaAnimation) return;
        int style = GetStyle(hwnd, GWL_STYLE);
        if (style != 0 && (style & WS_CAPTION) == 0)
            taskbarCaption = SetStyle(hwnd, GWL_STYLE, style | WS_CAPTION) != 0;
    }

    void FinishTaskbarTransition()
    {
        if (!taskbarCaption) return;
        taskbarCaption = false;
        var hwnd = new WindowInteropHelper(this).Handle;
        SetStyle(hwnd, GWL_STYLE, GetStyle(hwnd, GWL_STYLE) & ~WS_CAPTION);
        if (WindowState != WindowState.Maximized) return;
        // Windows includes the invisible resize frame on a maximized captioned
        // window. A layered WPF window needs the exact monitor work area.
        var work = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        const uint SWP_NOZORDER = 4, SWP_NOACTIVATE = 16;
        SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, work.Width, work.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    int ResizeCorner(IntPtr lParam)
    {
        // WM_NCHITTEST carries signed screen pixels. Convert pixel centers to
        // the same logical units as the clip, including on negative monitors.
        int packed = unchecked((int)lParam.ToInt64());
        var p = Root.PointFromScreen(new Point(unchecked((short)packed) + .5, (packed >> 16) + .5));
        var size = Root.RenderSize;
        double x = Math.Min(p.X, size.Width - p.X);
        double y = Math.Min(p.Y, size.Height - p.Y);
        // WindowChrome's 6x6 corner falls outside the visible rounded window.
        // A triangular band follows the arc without stealing title bar buttons.
        if (x < 0 || y < 0 || x + y > CornerRadius) return 0;
        const int HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        bool left = p.X < size.Width / 2;
        return p.Y < size.Height / 2 ? (left ? HTTOPLEFT : HTTOPRIGHT)
                                    : (left ? HTBOTTOMLEFT : HTBOTTOMRIGHT);
    }

    IntPtr WindowCommand(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024, WM_NCHITTEST = 0x0084;
        if (message == WM_NCHITTEST && WindowState == WindowState.Normal && Root.IsLoaded &&
            ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip &&
            !Sheet.IsVisible && !DeleteDialog.IsVisible && !StartupPrompt.IsVisible) {
            int corner = ResizeCorner(lParam);
            if (corner != 0) {
                handled = true;
                return (IntPtr)corner;
            }
        }
        if (message == WM_GETMINMAXINFO) {
            // A borderless layered window otherwise expands past the taskbar.
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var work = screen.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            info.MaxPosition = new(work.Left - screen.Bounds.Left, work.Top - screen.Bounds.Top);
            info.MaxSize = new(work.Width, work.Height);
            info.MinTrackSize = new((int)Math.Ceiling(MinWidth * dpi.DpiScaleX), (int)Math.Ceiling(MinHeight * dpi.DpiScaleY));
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
            return IntPtr.Zero;
        }
        const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_RESTORE = 0xF120;
        if (message != WM_SYSCOMMAND) return IntPtr.Zero;
        int command = (int)(wParam.ToInt64() & 0xFFF0);
        if (command == SC_MINIMIZE) {
            zoom?.Dispose();
            zoom = null;
            BeginTaskbarTransition(hwnd);
            return IntPtr.Zero;
        }
        if (WindowState == WindowState.Minimized) return IntPtr.Zero;
        if (command != SC_MAXIMIZE && !(command == SC_RESTORE && WindowState == WindowState.Maximized))
            return IntPtr.Zero;

        if (SuppressingZoomAnimation) {
            handled = true;
            return IntPtr.Zero;
        }
        bool restore = command == SC_RESTORE;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        System.Drawing.Rectangle target = default;
        if (Opacity > 0 && SystemParameters.ClientAreaAnimation && SystemParameters.MinimizeAnimation) {
            target = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (restore) {
                var normal = RestoreBounds;
                int Pixel(double v) => (int)Math.Round(v * scale);
                target = normal.IsEmpty ? default : new(Pixel(normal.Left), Pixel(normal.Top), Pixel(normal.Width), Pixel(normal.Height));
            }
        }
        zoom = ZoomFrame.Begin(hwnd, restore, Opacity > 0, CornerRadius * scale, target);
        if (zoom != null) _ = FinishZoom(zoom);
        return IntPtr.Zero;
    }

    async Task FinishZoom(ZoomFrame frame)
    {
        try { await frame.WaitForPaint(); }
        finally {
            frame.Dispose();
            if (zoom == frame) zoom = null;
        }
    }

    void UpdateCorners()
    {
        // The native window stays rectangular so the WPF clip retains fractional coverage.
        Root.Clip = WindowState == WindowState.Maximized ? null : CornerProfile.Shape(new Rect(Root.RenderSize), CornerRadius);
    }

    void RefreshWallpaper()
    {
        var sky = (Brush)FindResource("Sky");
        Root.SetValue(Lens.SceneProperty, new GlassScene(Root, sky));
        DemoArea.SetValue(Lens.SceneProperty, new GlassScene(DemoArea, sky));
    }

    internal void SetAuto()
    {
        Auto.IsChecked = Capture.AutoSave;
        SettingsAuto.IsChecked = Capture.AutoSave;
        SaveHint.Text = Capture.AutoSave ? "已开启 · 仅保存在本机" : "已关闭 · 保留已有记录";
    }
    internal void SetStatus(string value, bool online, int? battery = null)
    {
        if (online && battery is >= 0 and <= 100) {
            BatteryText.Text = $"{battery}%";
            BatteryFill.Width = 18.5 * battery.Value / 100;
            BatteryFill.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                battery <= 20 ? "DangerInk" : "StatusInk");
            Battery.ToolTip = $"iPhone 电量 {battery}%";
            System.Windows.Automation.AutomationProperties.SetName(Battery, (string)Battery.ToolTip);
            Battery.Visibility = Visibility.Visible;
            const string received = "已收到通知 · ";
            StatusText.Text = value.StartsWith(received, StringComparison.Ordinal) && value.Length >= received.Length + 5
                ? value.Substring(received.Length, 5) + " 收到" : "iPhone 在线";
        } else {
            Battery.Visibility = Visibility.Collapsed;
            BatteryText.Text = "";
            StatusText.Text = value;
        }
        Commands.SetStatus(DeviceStatus);
        StatusText.ToolTip = value;
        Dot.Fill = online ? Brushes.MediumSeaGreen : Brushes.DarkOrange;
    }
    string DeviceStatus => Battery.Visibility == Visibility.Visible
        ? $"iPhone 已连接 · 电量 {BatteryText.Text}" : StatusText.Text;
    internal async Task LoadRecords()
    {
        int version = ++reload;
        loading = true;
        try {
            var items = await Task.Run(HistoryEntry.Load);
            if (closed || version != reload) return;
            data = items;
            ApplyChanges();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            SetStatus("无法读取通知目录，请检查文件权限", false);
        } finally { if (version == reload) loading = false; }
    }
    void FileChanged(string path)
    {
        changed.Add(path);
        if (!timer.IsEnabled && !loading) timer.Start();
    }
    void ApplyChanges(int fallbackIndex = 0)
    {
        if (changed.Count > 0) {
            data.RemoveAll(n => changed.Contains(n.Path));
            foreach (var path in changed)
                if (HistoryEntry.Read(path) is {} entry) data.Add(entry);
            changed.Clear();
            data = data.OrderByDescending(x => x.Time).ThenByDescending(x => x.Path).ToList();
        }
        // Even hidden, older records can supply the name of a visible app.
        HistoryEntry.ResolveNames(data);
        var cutoff = Cutoff;
        recent = data.TakeWhile(e => e.Time >= cutoff).ToList();
        expiry.IsEnabled = !closed && preferences.RecentHours != 0;
        var current = (Apps.SelectedItem as Source)?.Key;
        var sources = new List<Source> { new("", "全部通知", recent.Count, new(new(0, "全部通知", "", "", 255))) };
        var previous = Apps.ItemsSource as List<Source>;
        foreach (var group in recent.GroupBy(x => x.SourceKey).OrderByDescending(g => g.Count())) {
            var first = group.First();
            // A source represents the app, even when one sender has a local avatar.
            var badge = previous?.FirstOrDefault(s => s.Key == group.Key)?.Badge
                ?? new NoticeBadge(new(0, first.App, "", "", first.Category, first.Bundle));
            sources.Add(new(group.Key, first.App, group.Count(), badge));
        }
        rebuilding = true;
        Apps.ItemsSource = sources;
        Apps.SelectedItem = sources.FirstOrDefault(s=>s.Key == current) ?? sources[0];
        rebuilding = false;
        Filter(fallbackIndex);
    }
    void Filter(int fallbackIndex = 0)
    {
        var current = SelectedPath;
        var marked = Batch ? Rows.SelectedItems.Cast<HistoryEntry>().Select(x => x.Path).ToHashSet() : null;
        string term = Query.Text.Trim(), source = (Apps.SelectedItem as Source)?.Key ?? "";
        var matches = recent.Where(x => x.Matches(source, term)).ToList();
        string range = preferences.RecentHours switch { 1 => "近 1 小时", 24 => "近 24 小时", 168 => "近 7 天", 720 => "近 30 天", _ => "" };
        CountText.Text = range == "" ? $"{matches.Count:N0} 条通知" : $"{range} · {matches.Count:N0} 条";
        CountText.ToolTip = data.Count > recent.Count ? $"已隐藏 {data.Count - recent.Count} 条较早通知，可在设置中查看全部" : null;
        Empty.Text = data.Count == 0 ? "还没有通知记录\n收到新通知后会显示在这里" :
            recent.Count == 0 ? $"{range}没有新通知\n在设置中选择「全部」可查看较早通知" :
            "没有找到匹配的通知" + (range == "" ? "" : $"\n当前只显示{range}的通知");
        matches = FoldRows(matches, ref current);
        Empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        rebuilding = true;
        Rows.ItemsSource = new System.Collections.ObjectModel.ObservableCollection<HistoryEntry>(matches);
        SelectMode.IsEnabled = matches.Count > 0;
        if (marked != null) {
            // Only retain visible records. A new notification is never implicitly selected.
            Rows.RestoreSelection(matches.Where(item => marked.Contains(item.Path)));
        } else {
            Rows.SelectedItem = matches.FirstOrDefault(x => x.Path == current)
                ?? matches.ElementAtOrDefault(Math.Min(fallbackIndex, matches.Count - 1));
        }
        rebuilding = false;
        ShowSelection(Rows.SelectedItems.Cast<HistoryEntry>().FirstOrDefault(x => x.Path == current));
    }

    void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Clear.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Filter();
    }
    void FilterChanged(object sender, SelectionChangedEventArgs e) { if (!rebuilding) Filter(); }
    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rebuilding) return;
        ShowSelection(e.AddedItems.Count == 1 ? e.AddedItems[0] as HistoryEntry : null);
    }
    void ShowSelection(HistoryEntry? entry = null)
    {
        if (Batch) {
            int count = Rows.SelectedItems.Count;
            SelectedCount.Text = $"已选 {count:N0} 条";
            DeleteSelected.IsEnabled = count > 0;
            SelectAllButton.IsEnabled = Rows.Items.Count > 0;
            SelectAllButton.Content = count > 0 && count == Rows.Items.Count ? "取消全选" : "全选";
        }
        entry ??= Rows.SelectedItem as HistoryEntry;
        if (ReferenceEquals(entry, Detail.DataContext)) return;
        Detail.DataContext = entry;
        DetailActions.Set(entry?.Title ?? "", entry?.Subtitle ?? "", entry?.Message ?? "", entry?.Bundle ?? "");
        Detail.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = entry == null ? Visibility.Visible : Visibility.Collapsed;
        ShowRaw(entry != null && RawPanel.Visibility == Visibility.Visible);
        Readable.ScrollToTop();
    }
    void AutoClicked(object sender, RoutedEventArgs e) { changeAuto(Auto.IsChecked == true); SetAuto(); }
    void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void CloseWindow(object sender, RoutedEventArgs e) => Close();
    void ClearSearch(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    void OnKey(object sender, KeyEventArgs e)
    {
        if (StartupPrompt.IsVisible) {
            if (e.Key == Key.Escape) { FinishStartupPrompt(); e.Handled = true; }
            return;
        }
        if (DeleteDialog.IsVisible) {
            if (e.Key == Key.Escape) { DismissDelete(sender, e); e.Handled = true; }
            return;
        }
        if (Sheet.IsVisible) {
            if (e.Key == Key.Escape) {
                if (UpdatesPanel.IsVisible) BackFromUpdates();
                else if (Commands.IsVisible) Commands.Back();
                else CloseSettings();
                e.Handled = true;
            }
            return;
        }
        bool listShortcuts = Rows.IsKeyboardFocusWithin || (Batch && !Query.IsKeyboardFocusWithin && !Raw.IsKeyboardFocusWithin);
        if (e.Key == Key.Escape && Batch) {
            CancelBatch(sender, e); e.Handled = true;
        } else if (e.Key == Key.Delete && listShortcuts) {
            DeleteSelection(sender, e); e.Handled = true;
        } else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A && listShortcuts) {
            if (!Batch) BeginSelection(sender, e);
            Rows.SelectAll(); e.Handled = true;
        } else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F) {
            Query.Focus(); Query.SelectAll(); e.Handled = true;
        } else if (e.Key == Key.Escape && Query.IsKeyboardFocused) Query.Clear();
    }
    internal void SyncSettings()
    {
        foreach (var (panel, value) in new[] { (Positions, preferences.Corner),
            (Durations, preferences.Seconds), (Privacy, (int)preferences.WeChat), (AppearanceModes, (int)preferences.Appearance),
            (Grouping, (int)preferences.Fold), (Intervals, preferences.FoldMinutes), (Recency, preferences.RecentHours) })
            foreach (RadioButton option in panel.Children)
                option.IsChecked = (string)option.Tag == value.ToString();
        Intervals.IsEnabled = preferences.Fold != FoldMode.Off;
        Intervals.Opacity = Intervals.IsEnabled ? 1 : .45;
    }
    void MenuClick(object sender, RoutedEventArgs e) => OpenSettings();
    internal void OfferStartup(Action completed)
    {
        if (!preferences.StartupPromptPending || StartupPrompt.IsVisible) return;
        afterStartupPrompt = completed;
        var state = loginStartup.Read();
        if (state.Registered && !state.BlockedByWindows) { FinishStartupPrompt(); return; }
        Panes.IsHitTestVisible = false;
        Panes.Effect = new BlurEffect { Radius = 12 };
        StartupPrompt.Visibility = Visibility.Visible;
        Motion.FadeIn(StartupPrompt);
        if (!state.Available || state.BlockedByWindows) ShowPromptIssue(state);
        SkipStartup.Focus();
    }

    void EnableStartupClick(object sender, RoutedEventArgs e)
    {
        var state = loginStartup.Set(true);
        if (state.Registered && !state.BlockedByWindows) FinishStartupPrompt();
        else ShowPromptIssue(state);
    }

    void ShowPromptIssue(LoginStartup.State state)
    {
        PromptHint.Text = state.Hint;
        PromptHint.SetResourceReference(TextBlock.ForegroundProperty, "DangerInk");
        if (!state.Available || state.BlockedByWindows) {
            EnableStartup.Visibility = Visibility.Collapsed;
            SkipStartup.Content = "知道了";
            SkipStartup.Focus();
        } else EnableStartup.Content = "重试";
    }

    void SkipStartupClick(object sender, RoutedEventArgs e) => FinishStartupPrompt();

    void FinishStartupPrompt()
    {
        preferences.StartupPromptPending = false;
        save?.Invoke(false);
        StartupPrompt.Visibility = Visibility.Collapsed;
        Panes.Effect = null;
        Panes.IsHitTestVisible = true;
        var completed = afterStartupPrompt;
        afterStartupPrompt = null;
        if (updatesRequested) { updatesRequested = settingsRequested = false; OpenUpdates(); }
        else if (settingsRequested) { settingsRequested = false; OpenSettings(); }
        else completed?.Invoke();
    }

    internal void OpenSettings()
    {
        if (StartupPrompt.IsVisible) { settingsRequested = true; return; }
        if (Sheet.IsVisible || DeleteDialog.IsVisible) return;
        UpdatesPanel.Visibility = Visibility.Collapsed;
        Commands.Visibility = Visibility.Collapsed;
        Options.Visibility = Visibility.Visible;
        SyncSettings();
        ShowStartupState(loginStartup.Read());
        // Disabling the controls changes the WPF list backgrounds and button opacity.
        // Block input instead and keep the normal visuals under the modal blur.
        Panes.IsHitTestVisible = false;
        Panes.Effect = new BlurEffect { Radius = 15 };
        Sheet.Visibility = Visibility.Visible;
        Motion.FadeIn(Sheet, 140);
        if (SystemParameters.ClientAreaAnimation)
            SheetOffset.BeginAnimation(TranslateTransform.YProperty, Motion.Ease(10,0,180));
        SettingsScroll.ScrollToTop();
        Done.Focus();
    }
    void CloseSettings()
    {
        if (dismissing) return;
        SaveTint();
        dismissing = true;
        Motion.FadeOut(Sheet, () => {
            dismissing = false;
            if (closed) return;
            Sheet.Visibility = Visibility.Collapsed;
            Panes.Effect = null;
            Panes.IsHitTestVisible = true;
            SettingsButton.Focus();
        });
    }
    void SaveTint()
    {
        if ((int)Tint.Value == preferences.GlassTint) return;
        preferences.GlassTint = (int)Tint.Value;
        save?.Invoke(false);
    }
    void DoneClick(object sender, RoutedEventArgs e) => CloseSettings();
    void DismissSheet(object sender, MouseButtonEventArgs e) => CloseSettings();
    void MoreClick(object sender, RoutedEventArgs e)
    {
        Options.Visibility = Visibility.Collapsed;
        Commands.Visibility = Visibility.Visible;
        Commands.Start(showMenu(),DeviceStatus);
        Motion.Navigate(Commands);
    }
    void ShowOptions()
    {
        Commands.Visibility = Visibility.Collapsed;
        Options.Visibility = Visibility.Visible;
        MoreButton.Focus();
        Motion.Navigate(Options, back:true);
    }
    void PreviewClick(object sender, RoutedEventArgs e) => demo?.Invoke();
    void SettingsAutoClick(object sender, RoutedEventArgs e) { changeAuto(SettingsAuto.IsChecked == true); SetAuto(); }
    void StartupClick(object sender, RoutedEventArgs e) =>
        ShowStartupState(loginStartup.Set(StartupSwitch.IsChecked == true));
    void ShowStartupState(LoginStartup.State state)
    {
        StartupSwitch.IsChecked = state.Registered;
        StartupSwitch.IsEnabled = state.Available;
        StartupHint.Text = state.Hint;
        System.Windows.Automation.AutomationProperties.SetHelpText(StartupSwitch, state.Hint);
    }
    void PreferenceClick(object sender, RoutedEventArgs e)
    {
        var option = (RadioButton)sender;
        int value = int.Parse((string)option.Tag);
        var old = preferences.WeChat;
        if (option.Parent == Positions) preferences.Corner = value;
        else if (option.Parent == Grouping || option.Parent == Intervals || option.Parent == Recency) {
            if (option.Parent == Grouping) preferences.Fold = (FoldMode)value;
            if (option.Parent == Intervals) preferences.FoldMinutes = value;
            if (option.Parent == Recency) preferences.RecentHours = value;
            unfolded.Clear();
            SyncSettings();
            ApplyChanges();
        }
        else if (option.Parent == Durations) preferences.Seconds = value;
        else if (option.Parent == AppearanceModes) {
            preferences.Appearance = (Appearance)value;
            GlassTheme.SetAppearance(preferences.Appearance);
        }
        else preferences.WeChat = (WeChatMode)value;
        save?.Invoke(old != preferences.WeChat);
    }
    async void ReloadClick(object sender, RoutedEventArgs e)
    {
        if (SystemParameters.ClientAreaAnimation)
            Spin.BeginAnimation(RotateTransform.AngleProperty, Motion.Ease(0,360,350));
        await LoadRecords();
    }
    void FolderClick(object sender, RoutedEventArgs e) => Open(null);
    internal string? SelectedPath => (Detail.DataContext as HistoryEntry)?.Path;
    void LocateClick(object sender, RoutedEventArgs e) => Open(SelectedPath);
    void Open(string? path)
    {
        try {
            Directory.CreateDirectory(Capture.Folder);
            if (path == null) Process.Start(new ProcessStartInfo(Capture.Folder) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
        } catch (Exception) { SetStatus("无法打开通知文件夹", false); }
    }
    void SelectTab(object sender, RoutedEventArgs e)
    {
        bool toRaw = sender == RawToggle;
        if (toRaw == Raw.IsVisible) return;
        ShowRaw(toRaw);
    }
    int copyVersion;
    async void CopyRaw(object sender, RoutedEventArgs e)
    {
        int version = ++copyVersion;
        bool copied = await PrivateClipboard.CopyAsync(CopyButton, Raw.Text);
        if (closed || version != copyVersion) return;
        CopyButton.Content = copied ? "已复制" : "重试";
        await Task.Delay(1450);
        if (!closed && version == copyVersion) CopyButton.Content = "复制原文";
    }
    void ToggleHex(object sender, RoutedEventArgs e)
    {
        var offset = Raw.VerticalOffset;
        Raw.Display(Raw.Text, !Raw.Expanded);
        HexToggle.Content = Raw.Expanded ? "精简 HEX" : "展开 HEX";
        Raw.ScrollToVerticalOffset(offset);
    }
    void ShowRaw(bool show)
    {
        copyVersion++;
        CopyButton.Content = "复制原文";
        Raw.Display("");
        RawToggle.IsChecked = show;
        DetailsToggle.IsChecked = !show;
        Readable.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        RawPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && SelectedPath is string path) {
            try {
                Raw.Display(File.ReadAllText(path));
                int bytes = System.Text.Encoding.UTF8.GetByteCount(Raw.Text);
                RawSize.Text = bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024d:F1} KB";
                CopyButton.IsEnabled = true;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Raw.Display("文件已移动或无法读取");
                RawSize.Text = "";
                CopyButton.IsEnabled = false;
            }
            HexToggle.Visibility = Raw.HasLongHex ? Visibility.Visible : Visibility.Collapsed;
            HexToggle.Content = "展开 HEX";
        }
    }
}
