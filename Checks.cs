using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace Inow;

// Off-screen rendering and protocol checks use only synthetic data.
internal static class Checks
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out WindowBounds bounds);
    [StructLayout(LayoutKind.Sequential)] struct WindowBounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);

    static void CheckCornerProfiles()
    {
        Assert(CornerProfile.Shape(new Rect(0, 0, 44, 44), 25) is EllipseGeometry);
        // Sidebar, segments, switch and slider must keep round ends at odd sizes.
        foreach (var (width, height) in new (double, double)[] {
            (213, 48), (213, 48.8), (213, 49), (213, 50), (350, 38), (68.8, 32),
            (58, 32), (34, 28), (36, 25), (310, 7)
        }) {
            double r = height / 2;
            var capsule = CornerProfile.Capsule(new Rect(0, 0, width, height));
            Assert(capsule.IsFrozen);
            foreach (double y in new[] { .25 * r, 1.75 * r })
                foreach (bool left in new[] { true, false }) {
                    bool Contains(double x) => capsule.FillContains(
                        new Point(left ? x : width - x, y), .01, ToleranceType.Absolute);
                    Assert(!Contains(.30 * r) && Contains(.38 * r));
                }
        }
        foreach (var (width, height, radius) in new[] {
            (374, 79, 28), (474, 680, 39), (48, 48, 13), (310, 48, 24), (4, 90, 2)
        }) {
            var rect = new Rect(0, 0, width, height);
            var outline = CornerProfile.Shape(rect, radius);
            var p = CornerProfile.For(rect.Size, radius);
            Assert(outline.IsFrozen && outline.Bounds == rect);
            // Compare the mask to the shader's implicit boundary around all four corners.
            var flattened = outline.GetFlattenedPathGeometry(.01, ToleranceType.Absolute);
            foreach (var segment in flattened.Figures[0].Segments.OfType<PolyLineSegment>())
                foreach (var point in segment.Points) {
                    double x = Math.Max(0, 1 - Math.Min(point.X, width - point.X) / p.X);
                    double y = Math.Max(0, 1 - Math.Min(point.Y, height - point.Y) / p.Y);
                    double f = Math.Pow(x, p.RoundX ? 2 : 3) + Math.Pow(y, p.RoundY ? 2 : 3);
                    Assert(Math.Abs(f - 1) < (p.RoundX || p.RoundY ? .04 : .003));
                }
        }
    }

    static void CheckSettingsOutlines(HistoryWindow w)
    {
        foreach (var strip in new[] { w.AppearanceModes, w.Positions, w.Durations, w.Privacy, w.Grouping, w.Intervals, w.Recency }) {
            Assert(strip.Parent is ContinuousBorder { IsCapsule: true });
            foreach (System.Windows.Controls.RadioButton option in strip.Children)
                Assert(option.Template.FindName("Pill", option) is ContinuousBorder { IsCapsule: true });
        }
        var track = (ContinuousBorder)w.SettingsAuto.Template.FindName("Track", w.SettingsAuto);
        var knob = (ContinuousBorder)w.SettingsAuto.Template.FindName("Knob", w.SettingsAuto);
        Assert(track.IsCapsule && knob.IsCapsule);
        double left = knob.TranslatePoint(new Point(), track).X;
        double right = track.ActualWidth - knob.ActualWidth - left;
        double inset = (track.ActualHeight - knob.ActualHeight) / 2;
        Assert(Math.Abs((w.SettingsAuto.IsChecked == true ? right : left) - inset) < 1);
        var slider = (System.Windows.Controls.Primitives.Track)w.Tint.Template.FindName("PART_Track", w.Tint);
        Assert(VisualTreeHelper.GetChild(slider.Thumb, 0) is ContinuousBorder { IsCapsule: true });
        Assert(w.MoreButton.Template.FindName("Hover", w.MoreButton) is ContinuousBorder { IsCapsule: true });
        Assert(w.Done.Template.FindName("ButtonLens", w.Done) is Lens { IsCapsule: true });
    }

    static void CheckResizeHitTests(HistoryWindow window)
    {
        const int WM_NCHITTEST = 0x84;
        var hwnd = new WindowInteropHelper(window).Handle;
        var size = window.Root.RenderSize;
        int Hit(double x, double y)
        {
            var p = window.Root.PointToScreen(new Point(x, y));
            int packed = ((int)Math.Round(p.X) & 0xffff) | ((int)Math.Round(p.Y) << 16);
            return (int)SendMessage(hwnd, WM_NCHITTEST, IntPtr.Zero, (IntPtr)packed);
        }
        // Exercise the visible arc, including shoulders outside the 6-DIP edge.
        foreach (var (x, y) in new[] { (12, 12), (16, 16), (23, 7), (7, 23) }) {
            Assert(window.Root.Clip.FillContains(new Point(x, y)));
            Assert(Hit(x, y) == 13 && Hit(size.Width - x, y) == 14);
            Assert(Hit(x, size.Height - y) == 16 && Hit(size.Width - x, size.Height - y) == 17);
        }
        Assert(Hit(3, 200) == 10 && Hit(size.Width - 3, 200) == 11);
        Assert(Hit(200, 3) == 12 && Hit(200, size.Height - 3) == 15);
        Assert(Hit(150, 24) == 2 && Hit(size.Width - 36, 37) == 1);
    }

    static void CheckWindowShape(HistoryWindow window)
    {
        const int WS_EX_LAYERED = 0x80000, COMPLEXREGION = 3;
        var handle = new WindowInteropHelper(window).Handle;
        Assert(window.AllowsTransparency && (GetStyle(handle, -20) & WS_EX_LAYERED) != 0);
        var clip = window.Root.Clip;
        Assert(clip is StreamGeometry && clip.IsFrozen && clip.Bounds == new Rect(window.Root.RenderSize));
        CheckResizeHitTests(window);
        // The transition starts before a 36-DIP circular arc, but retains its
        // diagonal inset. Check each shoulder, including after a restore.
        foreach (bool left in new[] { true, false })
            foreach (bool top in new[] { true, false }) {
                bool Contains(double x, double y) => clip.FillContains(new Point(
                    left ? x : clip.Bounds.Width - x, top ? y : clip.Bounds.Height - y), .01, ToleranceType.Absolute);
                Assert(!Contains(29,1) && Contains(33,1));
                Assert(!Contains(1,29) && Contains(1,33));
                Assert(!Contains(10,10) && Contains(11,11));
            }
        // A rounded GDI region would cut off WPF's partially covered pixels.
        var region = CreateRectRgn(0,0,0,0);
        try { Assert(GetWindowRgn(handle, region) != COMPLEXREGION); }
        finally { DeleteObject(region); }
    }

    static void CheckCornerAlpha(BitmapSource image, double scale)
    {
        int side = (int)Math.Ceiling(CornerProfile.For(new Size(image.Width, image.Height), 36).X * scale);
        var pixels = new byte[side * side * 4];
        foreach (int x in new[] { 0, image.PixelWidth - side })
            foreach (int y in new[] { 0, image.PixelHeight - side }) {
                image.CopyPixels(new Int32Rect(x, y, side, side), pixels, side * 4, 0);
                int partial = 0;
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] is > 0 and < 255) partial++;
                Assert(partial > side / 2);
            }
    }

    static void CheckRoundedCorners(FrameworkElement visual, FrameworkElement panel, bool solid = false)
    {
        visual.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth),
            (int)Math.Ceiling(visual.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(visual);
        var pixel = new byte[4];
        int Alpha(double x, double y) {
            var p = panel.TranslatePoint(new Point(x,y),visual);
            bmp.CopyPixels(new Int32Rect((int)p.X,(int)p.Y,1,1),pixel,4,0);
            return pixel[3];
        }
        foreach (double x in new[] { 3, panel.ActualWidth-4 })
            foreach (double y in new[] { 3, panel.ActualHeight-4 })
                Assert(Alpha(x,y) < 20);
        Assert(Alpha(panel.ActualWidth/2, panel.ActualHeight/2) > 160);
        if (solid) {
            foreach (double y in new[] { 6, panel.ActualHeight/2, panel.ActualHeight - 6 })
                Assert(Alpha(panel.ActualWidth/2, y) == 255);
        }
    }

    public static async Task Tray(MenuAction[] actions, string file)
    {
        GlassTheme.SetAppearance(Appearance.Light);
        foreach (var area in new[] { new System.Drawing.Rectangle(0,0,1920,1040),new System.Drawing.Rectangle(-1280,20,1280,720) }) {
            foreach (var x in new[] {area.Left, area.Right})
                foreach (var y in new[] {area.Top, area.Bottom+28})
                    foreach (int h in new[] {155, 467}) {
                        var p = TrayMenu.Position(area,new(x,y),TrayMenu.MenuWidth,h);
                        Assert(area.Contains(new System.Drawing.Rectangle(p.X,p.Y,TrayMenu.MenuWidth,h)));
                    }
        }
        var menu = new TrayMenu(actions,"已订阅 · 等待新通知 · Bluetooth 00:00:00:00:00:00") { ShowActivated=false, Topmost=false, Left=-18000,Top=-18000 };
        menu.Show();
        await Task.Delay(310);
        Assert(menu.Surface.ActualWidth <= 240 && menu.Surface.ActualHeight <= 460);
        CheckRoundedCorners(menu, menu.Surface, solid:true);
        void Render(string suffix)
        {
            menu.UpdateLayout();
            var root = (FrameworkElement)menu.Content;
            var canvas = new DrawingVisual();
            using (var dc = canvas.RenderOpen()) {
                dc.DrawRectangle((Brush)menu.FindResource("Sky"),null,new Rect(0,0,menu.ActualWidth,menu.ActualHeight));
                dc.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(0,0,menu.ActualWidth,menu.ActualHeight) },null,new Rect(0,0,menu.ActualWidth,menu.ActualHeight));
            }
            var image = new RenderTargetBitmap((int)menu.ActualWidth,(int)menu.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(canvas);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.ChangeExtension(file,suffix));
            png.Save(output);
        }
        Render("tray.png");
        GlassTheme.SetAppearance(Appearance.Dark);
        await Task.Delay(100);
        Render("tray-dark.png");
        CheckRoundedCorners(menu, menu.Surface, solid:true);
        GlassTheme.SetAppearance(Appearance.Light);
        foreach (var label in new[] {"蓝牙与连接", "文件与导出", "悬浮位置", "新通知停留时间"}) {
            var index = Array.FindIndex(actions,a=>a.Text == label);
            Assert(index >= 0 && actions[index].Children?.Length >= 4);
            await menu.Actions.Choose(index);
            menu.UpdateLayout();
            if (label == "文件与导出") Render("files.png");
            menu.Actions.Back();
        }
        await menu.Actions.Choose(Array.FindIndex(actions,a=>a.Text == "微信通知"));
        await Task.Delay(300);
        CheckRoundedCorners(menu, menu.Surface, solid:true);
        Render("privacy.png");
        menu.Actions.Back();
        menu.Close();
        GlassTheme.SetAppearance(Appearance.System);
    }

    public static async Task Windows(StackHost host, string file)
    {
        host.ClearImmediately();
        host.Seconds = 1;
        host.Push(new(1, "INOW · 测试", "悬浮显示测试", "这条通知将自动关闭"));
        host.Push(new(2, "INOW · 测试", "排列测试", "测试"));
        await Task.Delay(425);
        var cards = Application.Current.Windows.OfType<Popup>().OrderBy(p => p.Top).ToArray();
        Assert(cards.Length == 2 && cards[1].Top - cards[0].Top >= cards[0].ActualHeight - 17);
        foreach (var card in cards) {
            Assert(card.FontSize == card.Body.FontSize && card.Body.LineHeight >= card.Body.FontSize * 1.5);
            Assert(card.Heading.FontWeight == FontWeights.Medium && card.Heading.FontSize > card.Body.FontSize);
            int style = GetStyle(new WindowInteropHelper(card).Handle, -20);
            Assert((style & 0x08000088) == 0x08000088 && !card.IsActive && !card.ShowInTaskbar);
            CheckRoundedCorners(card.CanvasRoot,card.Bubble);
        }
        cards[0].Pin.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(cards[0].Pinned && cards[0].Pin.IsHitTestVisible && cards[0].Timestamp.Margin.Right > 50);
        if (SystemParameters.ClientAreaAnimation) {
            cards[0].DismissButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(cards[0].Leaving && !host.Contains(1));
            await Task.Delay(65);
        }
        host.Push(new(1, "INOW · 测试", "👩🏻‍💻", "👌🏽🇨🇳❤️1️⃣👨‍👩‍👧‍👦"));
        Assert(cards[0].Heading.Inlines.Single() is System.Windows.Documents.InlineUIContainer);
        Assert(cards[0].Body.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Count() == 5);
        host.Push(new(1, "INOW · 测试", "已更新", "测试"));
        Assert(cards[0].Body.Text == "测试" && cards[0].Heading.Text == "已更新");
        await Task.Delay(1250);
        Assert(host.Contains(1) && !host.Contains(2) && cards[0].IsVisible && cards[0].Bubble.Opacity == 1);
        host.Remove(1);
        Assert(!host.Contains(1));
        await Task.Delay(320);
        Assert(!cards[0].IsVisible);
        if (SystemParameters.ClientAreaAnimation && SystemParameters.WorkArea.Height >= 571)
            await CheckStackMotion(host, file);
        var devices = await Ancs.Paired();
        File.WriteAllText(file, $"PASS: rounded popup/menu alpha, layout, HWND styles, inactive, pin/update, expiry, remove, transitions. Paired BLE endpoints: {devices.Length}.");
    }

    static async Task CheckStackMotion(StackHost host, string file)
    {
        host.LeftSide = host.Bottom = true;
        for (int i = 1; i <= 3; i++) host.Push(new(i, "INOW · 测试", $"通知 {i}", "自动收起与补位测试"));
        var cards = Application.Current.Windows.OfType<Popup>().OrderBy(p => p.Id).ToArray();
        Assert(cards.Length == 3);
        double anchor = cards[0].Top, gap = cards[0].ActualHeight - 16;
        foreach (var card in cards) card.IsHitTestVisible = false;
        var frames = new System.Collections.Generic.List<(double time, double x, double alpha, double y2, double y3)>();
        void Sample(object? sender, EventArgs e)
        {
            var time = ((RenderingEventArgs)e).RenderingTime.TotalMilliseconds;
            frames.Add((time, cards[0].Left, cards[0].Bubble.Opacity, cards[1].Top, cards[2].Top));
        }
        CompositionTarget.Rendering += Sample;
        try {
            for (int i = 0; i < 50 && cards.Any(c => c.IsVisible); i++) await Task.Delay(100);
        } finally {
            CompositionTarget.Rendering -= Sample;
        }
        File.WriteAllLines(Path.ChangeExtension(file,"motion.txt"),frames.Select(f=>f.ToString()));
        Assert(cards.All(c => !c.IsVisible && !c.Moving));
        Assert(frames.Any(f => f.alpha > 0 && f.alpha < 1 && f.x < 4));
        Assert(frames.Any(f => f.alpha == 0 && f.y2 > anchor - gap + 1 && f.y2 < anchor - 1));
        Assert(frames.Any(f => Math.Abs(f.y2 - anchor) < 1 && Math.Abs(f.y3 - anchor + gap) < 1));
        Assert(frames.Any(f => Math.Abs(f.y3 - anchor) < 1));
        for (int i = 1; i < frames.Count; i++) Assert(frames[i].y3 >= frames[i-1].y3 - 1);
    }
    static void Assert(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException("Check failed at line " + line);
    }

    static async Task CheckStartupPrompt(string output)
    {
        string root = @"Software\INOW-Prompt-Test-" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Capture.Folder, "profiles");
        Directory.CreateDirectory(folder);
        string fresh = Path.Combine(folder, "INOW"), previous = Path.Combine(folder, "INPOW");
        Assert(AppData.Resolve(folder) == fresh);
        Directory.CreateDirectory(Path.Combine(previous, "Samples"));
        Assert(AppData.Resolve(folder) == previous);
        Directory.CreateDirectory(fresh);
        Assert(AppData.Resolve(folder) == fresh);
        string legacy = Path.Combine(folder, "legacy.json");
        File.WriteAllText(legacy, "{\"Seconds\":15}");
        Assert(Settings.Load(legacy) is { StartupPromptPending: false, Seconds: 15 });
        var startup = new LoginStartup(root, @"C:\Test Folder\INOW.exe");
        try {
            foreach (var allow in new[] { false, true }) {
                var path = Path.Combine(folder, allow + ".json");
                var settings = Settings.Load(path);
                Assert(settings.StartupPromptPending && !startup.Read().Registered);
                var w = new HistoryWindow(_ => {}, () => [], settings, _ => settings.Save(path), startup: startup) {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -16000, Top = -16000
                };
                try {
                    GlassTheme.SetAppearance(allow ? Appearance.Dark : Appearance.Light);
                    w.Show();
                    int completed = 0;
                    w.OfferStartup(() => completed++);
                    await Task.Delay(310);
                    Assert(w.StartupPrompt.IsVisible && !w.Panes.IsHitTestVisible && !startup.Read().Registered);
                    var bitmap = new RenderTargetBitmap((int)w.Root.ActualWidth, (int)w.Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(w.Root);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Path.ChangeExtension(output, allow ? "startup-dark.png" : "startup.png")))
                        png.Save(file);
                    var button = allow ? w.EnableStartup : w.SkipStartup;
                    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Assert(startup.Read().Registered == allow && !Settings.Load(path).StartupPromptPending);
                    w.OfferStartup(() => completed++);
                    Assert(completed == 1 && !w.StartupPrompt.IsVisible && w.Panes.IsHitTestVisible);
                    w.OpenSettings();
                    Assert(w.StartupSwitch.IsChecked == allow);
                } finally { w.Close(); }
            }
        } finally {
            GlassTheme.SetAppearance(Appearance.Light);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(root, false);
        }
    }

    public static async Task History(string output)
    {
        CheckCornerProfiles();
        Windows.Storage.Streams.IBuffer BatteryBytes(params byte[] bytes)
        {
            using var writer = new Windows.Storage.Streams.DataWriter();
            writer.WriteBytes(bytes);
            return writer.DetachBuffer();
        }
        Assert(PhoneBattery.Decode(BatteryBytes(0)) == 0 && PhoneBattery.Decode(BatteryBytes(100)) == 100);
        Assert(PhoneBattery.Decode(BatteryBytes(101)) == null && PhoneBattery.Decode(BatteryBytes(255)) == null);
        Assert(PhoneBattery.Decode(BatteryBytes(1,2)) == null && PhoneBattery.Decode(null) == null);
        var easing = Motion.Ease(0,1,160).EasingFunction;
        double previous = 0;
        for (int i = 1; i <= 100; ++i) {
            double value = easing.Ease(i / 100d);
            Assert(value >= previous && value <= 1);
            previous = value;
        }
        Assert(previous == 1);
        Capture.Folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "test-" + Guid.NewGuid().ToString("N"));
        await CheckStartupPrompt(output);
        Assert(new Settings().AutoSave && Capture.AutoSave);
        DateTimeOffset start = DateTimeOffset.Now.Date.AddHours(18).AddMinutes(42);
        Capture.Sample Write(int n)
        {
            var fields = n switch {
                1 => ("ph.telegra.Telegraph", "周末骑行 🚲🌳", "", "周六早上八点，湖边集合。☀️", 4),
                8 => ("com.tencent.xin", "林晓", "", "收到，明天见。", 4),
                4 => ("com.tencent.xin", "苏宁", "", "咖啡已经取好了，老地方见。", 4),
                5 => ("com.apple.mobilecal", "周会", "", "周五 10:30 · 线上会议", 5),
                19 => ("com.apple.reminders", "长通知", "", new string('长', 180), 0),
                26 => ("com.apple.mobilemail", "登录确认", "验证码", "012305，五分钟内有效。详情请见 https://accounts.example.com/login", 6),
                _ => (n % 4) switch {
                0 => ("com.tencent.xin", "林晓", "项目讨论", "我把修改后的文件发给你了，明早一起过一遍吧。", 4),
                1 => ("com.apple.mobilecal", "产品设计评审", "", "10 分钟后开始 · 3 楼会议室", 5),
                2 => ("com.apple.mobilemail", "陈嘉宁", "周五的会议纪要", "附件里有更新后的时间表。", 6),
                _ => ("com.apple.reminders", "取快递", "", "到家前去一趟驿站", 0)
                }
            };
            var evt = new Capture.Sample([0,0,(byte)fields.Item5,1,(byte)n,0,0,0], start.AddMinutes(-n*9));
            Assert(evt.Save());
            evt.Add(Protocol.Request((uint)n), [0,0,0,0,0], [fields.Item1,fields.Item2,fields.Item3,fields.Item4]);
            Assert(evt.Save());
            return evt;
        }
        for(int i=0; i<28; i++) Write(i);
        Assert(HistoryEntry.Load().Count == 28);
        Capture.Start(history: true);
        Write(28);
        Capture.Stop();
        Assert(Capture.AutoSave && Capture.RefreshSummary() == 29);
        var options = new Settings();
        bool changedPrivacy = false;
        string testRoot = @"Software\INOW-Check-" + Guid.NewGuid().ToString("N");
        const string testExe = @"C:\Test Folder\通知\INOW.exe";
        var startup = new LoginStartup(testRoot, testExe);
        var updateFixture = new ReleaseFixture { Size = 81_374_324 };
        using var updateClient = new System.Net.Http.HttpClient(updateFixture);
        var updates = new SoftwareUpdates(() => false, () => throw new InvalidOperationException(), new UpdateFeed(updateClient));
        var w = new HistoryWindow(b=> Capture.AutoSave=b, ()=>[new("选择已配对的 iPhone","\uE8EA",
            Load: () => Task.FromResult<MenuAction[]>([
                new("iPhone Pro", "\uE8EA", () => {}, Checked:true), new("Keyboard", "\uE8EA", () => {})
            ]))], options, b=>changedPrivacy=b, startup:startup, updates:updates) { ShowActivated=false, ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-16000,Top=-16000 };
        w.SetStatus("通知通道正常 · 等待新通知",true,64);
        w.Show();
        await w.LoadRecords();
        await Task.Delay(250);
        Assert(w.Rows.Items.Count==29 && w.Apps.Items.Count==6);
        var appRow = (System.Windows.Controls.ListBoxItem)w.Apps.ItemContainerGenerator.ContainerFromIndex(0);
        Assert(appRow.Template.FindName("Bg", appRow) is ContinuousBorder { IsCapsule: true });
        Assert(w.FontSize == w.Query.FontSize && w.FontFamily.Equals(w.FindResource("InterfaceFont")));
        Assert(w.DetailHeading.FontWeight == FontWeights.Medium && w.DetailBody.LineHeight >= w.DetailBody.FontSize * 1.5);
        async Task CheckSelected(int index)
        {
            var entry = (HistoryEntry)w.Rows.Items[index];
            var row = (System.Windows.Controls.ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromIndex(index);
            row.IsSelected = true;
            await w.Dispatcher.InvokeAsync(() => w.UpdateLayout(), System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert(ReferenceEquals(entry, w.Rows.SelectedItem));
            Assert(ReferenceEquals(entry, w.Detail.DataContext));
            Assert(w.SelectedPath == entry.Path);
            Assert(w.DetailApp.Value == entry.App && w.DetailBundle.Text == entry.Bundle);
            Assert(w.DetailHeading.Value == entry.Heading && w.DetailBody.Value == entry.Body);
        }
        await CheckSelected(1);
        Assert(w.DetailHeading.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Count() == 2);
        Assert(w.DetailBody.Inlines.LastInline is System.Windows.Documents.InlineUIContainer);
        await CheckSelected(0);
        Assert(w.DetailBody.Text == w.DetailBody.Value);
        var template = (DataTemplate)w.FindResource("IconTemplate");
        var icon = new System.Windows.Controls.ContentPresenter { ContentTemplate = template };
        var telegram = w.Rows.Items.Cast<HistoryEntry>().First(x=>x.Bundle=="ph.telegra.Telegraph");
        Assert(telegram.App == "Telegram");
        var missingIcon = new HistoryEntry("", start.LocalDateTime, "", "iPhone", "", "", "", false, false, 4);
        foreach (var item in new[] { telegram, missingIcon, w.Rows.Items.Cast<HistoryEntry>().First(x=>x.Bundle=="com.apple.mobilecal"), telegram }) {
            icon.Content = item.Badge;
            icon.Measure(new Size(38,38));
            icon.Arrange(new Rect(0,0,38,38));
            var fallback = (FrameworkElement)template.FindName("Fallback", icon);
            Assert(fallback.Visibility == (item.Badge.Icon == null && item.Badge.Kind == "" ? Visibility.Visible : Visibility.Collapsed));
        }
        var root = w.Root;
        void Snapshot(string path, double scale = 1)
        {
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale),
                (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            CheckCornerAlpha(bitmap, scale);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path);
            png.Save(file);
        }
        void Click(System.Windows.Controls.Primitives.ButtonBase button)
            => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        async Task CheckAppSources()
        {
            string previous = Capture.Folder;
            Capture.Folder = Path.Combine(previous,"app-sources");
            try {
                const string home = "com.xiaomi.mihome";
                var now = DateTimeOffset.Now;
                void Add(byte id, string bundle, string? label)
                {
                    var sample = new Capture.Sample([0,0,0,1,id,0,0,0],now.AddSeconds(id));
                    sample.Add(Protocol.Request(id),[],[bundle,"设备提醒","","测试通知 " + id]);
                    if (label != null) sample.Add([1,..Encoding.UTF8.GetBytes(bundle),0,0],[],[label]);
                    Assert(sample.Save());
                }
                for (byte i = 1; i <= 6; ++i) Add(i, i == 6 ? "COM.XIAOMI.MIHOME" : home,
                    i <= 3 ? "米家" : i == 4 ? "mihome" : null);
                Add(7,"org.example.lighting",null);
                Add(9,"",null);
                await w.LoadRecords();
                var sources = w.Apps.Items.Cast<HistoryWindow.Source>().ToList();
                Assert(sources.Count == 4 && sources[0].Count == 8);
                Assert(sources.Single(s => s.Label == "米家").Count == 6 && sources.All(s => s.Label != "mihome"));
                w.Apps.SelectedItem = sources.Single(s => s.Count == 6);
                Assert(w.Rows.Items.Count == 6 && w.DetailApp.Value == "米家");
                Assert(w.Rows.Items.Cast<HistoryEntry>().All(x=>x.AppCaption == "米家" &&
                    x.Bundle.Equals(home,StringComparison.OrdinalIgnoreCase)));
                w.Query.Text = "mihome";
                Assert(w.Rows.Items.Count == 6);
                w.Query.Clear();
                Snapshot(Path.ChangeExtension(output,"sources.png"));
                w.Apps.SelectedItem = sources.Single(s => s.Label == "lighting");
                Add(8,"org.example.other","灯光助手");
                Add(10,"org.example.lighting","灯光助手");
                Add(11,"org.example.lighting",null);
                await Task.Delay(360);
                Assert(w.Apps.Items.Cast<HistoryWindow.Source>().Count(s => s.Label == "灯光助手") == 2);
                Assert(w.Apps.SelectedItem is HistoryWindow.Source { Label:"灯光助手", Count:3 });
                Assert(w.Rows.Items.Count == 3 && w.DetailApp.Value == "灯光助手");
                await w.LoadRecords();
                Assert(w.Rows.Items.Cast<HistoryEntry>().All(x=>x.App == "灯光助手") && w.Rows.Items.Count == 3);
                w.Apps.SelectedIndex = 0;
            } finally { Capture.Folder = previous; }
        }
        await CheckAppSources();
        async Task Features()
        {
            string previousFolder = Capture.Folder;
            Capture.Folder = Path.Combine(previousFolder, "feature-cases");
            var now = DateTimeOffset.Now;
            const string chat = "com.tencent.xin";
            void Add(int minutes, string app, string sender, string message, byte category = 4)
            {
                var sample = new Capture.Sample([0,0,category,1,(byte)minutes,0,0,0], now.AddMinutes(-minutes));
                sample.Add(Protocol.Request((uint)minutes), new byte[64], [app,sender,"",message]);
                Assert(sample.Save());
            }
            Add(0,chat,"林晓","验证码 012305，五分钟内有效。");
            Add(1,chat,"林晓","刚收到，我转给你。");
            Add(2,chat,"苏宁","咖啡已经取好了，老地方见。");
            Add(4,chat,"林晓","在的。");
            Add(7,"com.apple.mobilemail","陈嘉宁","设计稿已更新，附件里有标注。",6);
            Add(9,"ph.telegra.telegraph","周末骑行 🚲","湖边集合，记得带水。");
            Add(10,"ph.telegra.telegraph","周末骑行 🚲","周六早上八点。");
            Add(12,"com.apple.mobilecal","产品评审","明天上午十点 · 3 楼会议室",5);
            Add(13,chat,"林晓","等我一下。");
            Add(15, chat,"技术讨论","API 密钥：Demo_Only-Example002");
            Add(85,chat,"林晓","昨天的照片已发给你。");
            await w.LoadRecords();
            w.Rows.SelectedIndex = 0;
            await Task.Delay(220);
            Assert(w.Rows.Items.Count == 8 && w.DetailActions.CopyLabel.Text == "012305");
            CheckBaseline(w.DetailBody, w.DetailActions);
            Assert(((HistoryEntry)w.Rows.Items[0]).Group?.Count == 3);
            Snapshot(Path.ChangeExtension(output,"groups.png"));
            void ToggleFirst()
            {
                root.UpdateLayout();
                var row = (System.Windows.Controls.ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromIndex(0);
                var toggle = (System.Windows.Controls.Button)row.Template.FindName(
                    ((HistoryEntry)row.DataContext).Group!.Expanded ? "LessButton" : "FoldButton", row);
                Assert(toggle.IsVisible);
                Click(toggle);
            }
            if (Environment.GetEnvironmentVariable("INOW_BENCH") == "1") {
                var report = new System.Text.StringBuilder();
                async Task Measure(string label, Window window, Action toggle, Func<StackMotion> motion)
                {
                    await Task.Delay(100);
                    var watch = new System.Diagnostics.Stopwatch();
                    var times = new System.Collections.Generic.List<double> { 0 };
                    int sizes = 0, layouts = 0;
                    TimeSpan? last = null;
                    void Render(object? s, EventArgs e) {
                        var frame = ((RenderingEventArgs)e).RenderingTime;
                        if (frame == last || !motion().Moving) return;
                        last = frame;
                        times.Add(watch.Elapsed.TotalMilliseconds);
                    }
                    void Size(object s, SizeChangedEventArgs e) => sizes++;
                    void Layout(object? s, EventArgs e) => layouts++;
                    window.SizeChanged += Size;
                    window.LayoutUpdated += Layout;
                    CompositionTarget.Rendering += Render;
                    watch.Start();
                    toggle();
                    var setup = watch.Elapsed.TotalMilliseconds;
                    await Task.Delay(445);
                    CompositionTarget.Rendering -= Render;
                    window.SizeChanged -= Size;
                    window.LayoutUpdated -= Layout;
                    var gaps = times.Skip(1).Zip(times,(a,b)=>a-b).Order().ToArray();
                    if (gaps.Length > 0)
                        report.AppendLine($"{label} setup {setup:F1} first {times[1]:F1} frames {gaps.Length} median {gaps[gaps.Length/2]:F1} p95 {gaps[(int)(gaps.Length*.95)]:F1} worst {gaps[^1]:F1} layouts {layouts} sizes {sizes}");
                }
                for (int i=0;i<6;i++)
                    await Measure(i%2==0 ? "history+" : "history-",w,ToggleFirst,()=>((HistoryEntry)w.Rows.Items[0]).Group!.Motion);
                var popup = new Popup(new(1,"信息","测试","第一条",4),0) { Left=-16000,Top=-16000,Topmost=false,WindowStartupLocation=WindowStartupLocation.Manual };
                try {
                    popup.Show();
                    popup.SetNotice(new(2,"信息","测试","第二条",4),0);
                    popup.SetNotice(new(3,"信息","测试","第三条",4),0);
                    for (int i=0;i<6;i++)
                        await Measure(i%2==0 ? "popup+" : "popup-",popup,()=>Click(i%2==0 ? popup.StackToggle : popup.LessButton),()=>popup.FoldMotion);
                    File.WriteAllText(Path.ChangeExtension(output,"timing.txt"),report.ToString());
                } finally { popup.Close(); Capture.Folder = previousFolder; }
                return;
            }
            ToggleFirst();
            Assert(w.Rows.Items.Count == 10);
            var flight = ((HistoryEntry)w.Rows.Items[0]).Group!.Motion;
            if (SystemParameters.ClientAreaAnimation) Assert(flight.Moving);
            await Task.Delay(145);
            Snapshot(Path.ChangeExtension(output,"opening.png"));
            await Task.Delay(250);
            Snapshot(Path.ChangeExtension(output,"unfold.png"));
            Assert(flight.Progress == 1 && !flight.Moving);
            ToggleFirst();
            await Task.Delay(340);
            Assert(w.Rows.Items.Count == 8);
            Click(w.SelectMode);
            Assert(w.Rows.Items.Count == 11 && w.Rows.SelectedItems.Count == 0);
            Click(w.CancelSelection);
            Assert(w.Rows.Items.Count == 8);
            w.Query.Text = "林晓";
            Assert(w.Rows.Items.Count == 5);
            w.Query.Clear();
            w.Query.Text = "技术讨论";
            string? copied = null;
            w.DetailActions.Copy = s => { copied = s; return Task.FromResult(true); };
            Assert(!w.DetailBody.Value.Contains("Demo_Only") && !((HistoryEntry)w.Rows.Items[0]).Preview.Contains("Demo_Only"));
            Click(w.DetailActions.CopyButton);
            Assert(copied == "Demo_Only-Example002");
            w.Query.Clear();
            w.Rows.SelectedIndex = 0;
            Click(w.RawToggle);
            await Task.Delay(200);
            Assert(w.Raw.HasLongHex && w.HexToggle.IsVisible);
            Snapshot(Path.ChangeExtension(output,"inspector.png"));
            Click(w.HexToggle);
            Assert(w.Raw.Expanded && w.Raw.Text == File.ReadAllText(w.SelectedPath!));
            Click(w.DetailsToggle);
            GlassTheme.SetAppearance(Appearance.Dark);
            await Task.Delay(240);
            Snapshot(Path.ChangeExtension(output,"groups-dark.png"));
            Click(w.RawToggle);
            await Task.Delay(150);
            Snapshot(Path.ChangeExtension(output,"inspector-dark.png"));
            Click(w.DetailsToggle);
            GlassTheme.SetAppearance(Appearance.Light);
            Click(w.SettingsButton);
            await Task.Delay(300);
            void Choose(SegmentStrip strip, int i)
            {
                var option = (System.Windows.Controls.RadioButton)strip.Children[i];
                option.IsChecked = true;
                Click(option);
                root.UpdateLayout();
            }
            Choose(w.Grouping,2);
            Assert(w.Rows.Items.Count == 6);
            Choose(w.Grouping,0);
            Assert(!w.Intervals.IsEnabled && w.Rows.Items.Count == 11);
            Choose(w.Grouping,1);
            Choose(w.Intervals,0);
            Assert(w.Rows.Items.Count == 9);
            Choose(w.Intervals,1);
            Choose(w.Recency,1);
            Assert(w.Rows.Items.Count == 7 && HistoryEntry.Load().Count == 11);
            w.SettingsScroll.ScrollToBottom();
            await Task.Delay(260);
            Snapshot(Path.ChangeExtension(output,"organize.png"));
            Choose(w.Recency,0);
            Assert(w.Rows.Items.Count == 8);
            Click(w.Done);
            await Task.Delay(210);
            Capture.Folder = previousFolder;
            await w.LoadRecords();
            Assert(w.Rows.Items.Count == 29);
        }
        await Features();
        if (Environment.GetEnvironmentVariable("INOW_BENCH") == "1") { w.Close(); return; }
        var area = new Rect(-16000,-16000,1200,900);
        var host = new StackHost(area) { Bottom=true, Fold=FoldMode.Sender, Seconds=0 };
        try {
            for (int i=1; i<=3; ++i) host.Push(new(i,"信息","测试","通知 " + i,4,"com.apple.mobilesms"));
            host.Push(new(4,"信息","其他","另一组",4,"com.apple.mobilesms"));
            await Task.Delay(300);
            var popups = Application.Current.Windows.OfType<Popup>().OrderBy(p=>p.Id).ToArray();
            Assert(popups.Length == 2);
            var first = popups[0];
            int resizeCount = 0;
            double maxDrift = 0, maxGapError = 0;
            var hwnd = new WindowInteropHelper(first).Handle;
            Assert(GetWindowRect(hwnd, out var initial));
            first.SizeChanged += (_,_) => resizeCount++;
            void Track(object? sender, EventArgs e) {
                if (!GetWindowRect(hwnd, out var actual)) return;
                maxDrift = Math.Max(maxDrift,Math.Abs(actual.Bottom - initial.Bottom));
                maxGapError = Math.Max(maxGapError,Math.Abs(area.Bottom - first.VisibleHeight + 16 -
                    popups[1].Top - popups[1].ActualHeight));
            }
            CompositionTarget.Rendering += Track;
            try {
                for (int i = 0; i < 2; i++) {
                    Click(first.StackToggle);
                    await Task.Delay(400);
                    Assert(first.Older.IsVisible && first.Older.ActualHeight >= 100);
                    Click(first.LessButton);
                    await Task.Delay(330);
                    Assert(!first.Older.IsVisible);
                }
            } finally { CompositionTarget.Rendering -= Track; }
            if (SystemParameters.ClientAreaAnimation) {
                if (resizeCount > 8 || maxDrift > 2 || maxGapError > 3)
                    throw new InvalidOperationException($"Bottom stack sizes={resizeCount} drift={maxDrift} gap={maxGapError}");
            }
        } finally { host.ClearImmediately(); }
        async Task CheckRowAction(string suffix)
        {
            root.UpdateLayout();
            var row = (System.Windows.Controls.ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromIndex(0);
            var frame = (System.Windows.Controls.Grid)row.Template.FindName("Frame", row);
            var presenter = frame.Children.OfType<System.Windows.Controls.ContentPresenter>().Single();
            FrameworkElement Part(string name) => (FrameworkElement)w.Rows.ItemTemplate.FindName(name, presenter);
            var action = (System.Windows.Controls.Button)Part("DeleteOne");
            var time = Part("TimeLabel");
            Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), frame), element.RenderSize);
            var textBounds = Bounds(Part("RowCopy"));
            var timeBounds = Bounds(time);
            var size = frame.RenderSize;
            Assert(action.Visibility == Visibility.Hidden && time.IsVisible);
            action.Visibility = Visibility.Visible;
            await Task.Delay(150);
            Snapshot(Path.ChangeExtension(output, suffix));
            Assert(action.IsVisible && time.IsVisible && timeBounds == Bounds(time));
            Assert(size == frame.RenderSize && textBounds == Bounds(Part("RowCopy")));
            Assert(Bounds(action).Left >= textBounds.Right && Bounds(action).Top >= timeBounds.Bottom);
            Assert(Bounds(action).Right < size.Width && Bounds(action).Bottom < size.Height);
            action.ClearValue(UIElement.VisibilityProperty);
            Assert(action.Visibility == Visibility.Hidden);
        }
        var listScroll = (System.Windows.Controls.ScrollViewer)VisualTreeHelper.GetChild(w.Rows, 0);
        void CheckVisibleRows()
        {
            root.UpdateLayout();
            var viewport = (FrameworkElement)listScroll.Template.FindName("PART_ScrollContentPresenter", listScroll);
            var panel = (System.Windows.Controls.VirtualizingStackPanel)VisualTreeHelper.GetChild(
                (FrameworkElement)listScroll.Content, 0);
            int visible = 0;
            foreach (System.Windows.Controls.ListBoxItem row in panel.Children) {
                if (!row.IsVisible) continue;
                var pos = row.TranslatePoint(new Point(), viewport);
                if (pos.Y >= viewport.ActualHeight || pos.Y + row.ActualHeight <= 0) continue;
                visible++;
                var card = (FrameworkElement)row.Template.FindName("Frame", row);
                double left = card.TranslatePoint(new Point(), viewport).X;
                double right = viewport.ActualWidth - left - card.ActualWidth;
                Assert(Math.Abs(left - 8) <= 1 && Math.Abs(right - 8) <= 1);
            }
            Assert(visible > 0);
        }
        (double left, double right) CardEdges(bool scrolling)
        {
            root.UpdateLayout();
            Assert((listScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible) == scrolling);
            var row = (System.Windows.Controls.ListBoxItem)w.Rows.ItemContainerGenerator.ContainerFromIndex(0);
            var frame = (FrameworkElement)row.Template.FindName("Frame", row);
            double left = frame.TranslatePoint(new Point(), root).X;
            return (left, left + frame.ActualWidth);
        }
        await Task.Delay(310);
        Snapshot(output);
        Assert(w.Battery.IsVisible && w.BatteryText.Text == "64%" && Math.Abs(w.BatteryFill.Width - 11.84) < .01);
        w.SetStatus("正在连接 iPhone…",false,64);
        Assert(!w.Battery.IsVisible && w.BatteryText.Text == "");
        w.SetStatus("通知通道正常 · 等待新通知",true);
        Assert(!w.Battery.IsVisible);
        w.SetStatus("通知通道正常 · 等待新通知",true,64);
        await CheckRowAction("row-action.png");
        CheckRoundedCorners(root, root, solid:true);
        CheckWindowShape(w);
        Snapshot(Path.ChangeExtension(output, "125.png"), 1.25);
        var edges = CardEdges(true);
        var thumbBar = (FrameworkElement)listScroll.Template.FindName("PART_VerticalScrollBar", listScroll);
        Assert(thumbBar.TranslatePoint(new Point(), root).X >= edges.right + 4);
        w.Query.Text = "骑行";
        Assert(w.Rows.Items.Count == 1);
        Assert(CardEdges(false) == edges);
        Snapshot(Path.ChangeExtension(output, "filtered.png"));
        w.Query.Clear();
        Assert(CardEdges(true) == edges);
        listScroll.ScrollToVerticalOffset(120);
        root.UpdateLayout();
        Assert(listScroll.VerticalOffset > 0);
        listScroll.ScrollToTop();
        root.UpdateLayout();
        await CheckSelected(1);
        await Task.Delay(180);
        Snapshot(Path.ChangeExtension(output, "emoji.png"));
        w.Rows.SelectedIndex = 26;
        await Task.Delay(180);
        Assert(w.DetailActions.CopyButton.IsVisible && w.DetailActions.LinkButton.IsVisible);
        Assert(w.DetailActions.CopyLabel.Text == "012305");
        Snapshot(Path.ChangeExtension(output, "actions.png"));
        Snapshot(Path.ChangeExtension(output, "actions125.png"), 1.25);
        var quick = w.DetailActions;
        Assert(quick.CopyGlyph.Opacity < 1 && quick.CopyButton.Foreground == w.DetailBody.Foreground);
        Assert(quick.LinkButton.Foreground == w.DetailBody.Foreground);
        CheckActionGap(root, quick);
        var probe = new Popup(new(-8, "信息", "登录验证", "验证码 012345https://accounts.example.com/login", 4), 0) {
            Left = -16000, Top = -16000, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        try {
            probe.Show();
            probe.UpdateLayout();
            CheckBaseline(probe.Body, probe.Actions);
            CheckActionGap(probe.CanvasRoot, probe.Actions);
            probe.SetNotice(new(170, "信息", "登录验证", "这是第二条", 4), 5);
            probe.SetNotice(new(171, "信息", "登录验证", "这是第三条", 4), 5);
            var heights = new System.Collections.Generic.List<double>();
            void TrackStack(object? sender, EventArgs e) => heights.Add(probe.Bubble.ActualHeight);
            CompositionTarget.Rendering += TrackStack;
            try {
                Click(probe.StackToggle);
                await Task.Delay(425);
            } finally { CompositionTarget.Rendering -= TrackStack; }
            if (SystemParameters.ClientAreaAnimation)
                Assert(heights.Distinct().Count() > 2 && heights[^1] > heights[0]);
            Assert(probe.Older.IsVisible && probe.Older.ActualHeight >= 100 && probe.CanvasRoot.ActualHeight >= 180);
            Assert(probe.OlderItems.Children.Count == 2 && probe.FoldMotion.Progress == 1);
            var earlierCard = (ToastFace)((StackReveal)probe.OlderItems.Children[1]).Child;
            CheckActionGap(probe.CanvasRoot, earlierCard.Actions);
            Click(probe.LessButton);
            await Task.Delay(350);
            Assert(!probe.Older.IsVisible && probe.Layers.ActualHeight == 16);
            probe.RemoveMember(171);
            probe.RemoveMember(170);
            probe.UpdateLayout();
            CheckActionGap(probe.CanvasRoot,probe.Actions);
        } finally { probe.Close(); }
        await Task.Delay(230);
        Snapshot(Path.ChangeExtension(output, "actions-open.png"));
        Point LinkPosition() => quick.LinkButton.TranslatePoint(new Point(), root);
        Point originalPosition = LinkPosition();
        string? copiedCode = null;
        quick.Copy = value => { copiedCode = value; return Task.FromResult(true); };
        Click(quick.CopyButton);
        Assert(copiedCode == "012305" && quick.Tick.Visibility == Visibility.Visible);
        if (SystemParameters.ClientAreaAnimation) Assert(quick.Tick.HasAnimatedProperties);
        await Task.Delay(400);
        Assert(quick.Tick.StrokeDashOffset == 0 && quick.Feedback.Opacity == 1 && quick.CopyContents.Opacity == 0);
        Assert(LinkPosition() == originalPosition);
        CheckActionGap(root, quick);
        Snapshot(Path.ChangeExtension(output, "copied.png"));
        Click(quick.CopyButton);
        await Task.Delay(1280);
        Assert(quick.Feedback.Opacity == 1 && LinkPosition() == originalPosition);
        await Task.Delay(610);
        Assert(quick.Feedback.Opacity == 0 && quick.CopyContents.Opacity == 1 && LinkPosition() == originalPosition);
        quick.Copy = _ => Task.FromResult(false);
        Click(quick.CopyButton);
        Assert(quick.Tick.Visibility == Visibility.Hidden && quick.FeedbackLabel.Text == "请重试");
        await CheckSelected(0);
        Assert(!quick.IsVisible && quick.Feedback.Opacity == 0);
        var selected = w.Rows.SelectedItem;
        var before = new[] { w.Apps.RenderSize, w.Rows.RenderSize, w.Detail.RenderSize };
        Click(w.SettingsButton);
        Assert(w.Sheet.IsVisible && !w.Panes.IsHitTestVisible && w.SettingsAuto.IsChecked == true);
        await Task.Delay(460);
        Snapshot(Path.ChangeExtension(output, "settings.png"));
        CheckSettingsOutlines(w);
        Click(w.SoftwareButton);
        await Task.Delay(225);
        Assert(w.UpdatesPanel.IsVisible && w.AutoCheckSwitch.IsChecked == true);
        Assert(updates.CanInstall && w.UpdateAction.IsEnabled && w.UpdateDot.IsVisible);
        string? openedPage = null;
        w.OpenBrowser = url => openedPage = url;
        Assert(w.RepositoryPage.IsVisible && w.RepositoryPage.Focusable && w.RepositoryPage.ActualHeight >= 40);
        Click(w.RepositoryPage);
        Assert(openedPage == "https://github.com/bollus/INOW");
        Click(w.ReleasePage);
        Assert(openedPage == updates.Release!.Notes && openedPage != AppRelease.Repository);
        Snapshot(Path.ChangeExtension(output,"update.png"));
        w.AutoCheckSwitch.IsChecked = false;
        Click(w.AutoCheckSwitch);
        Assert(!options.AutoCheckUpdates);
        updateFixture.Offline = true;
        await updates.CheckAsync();
        Assert(updates.State == UpdateState.Failed);
        GlassTheme.SetAppearance(Appearance.Dark);
        await Task.Delay(150);
        Snapshot(Path.ChangeExtension(output,"update-error.png"));
        Click(w.RepositoryPage);
        Assert(openedPage == AppRelease.Repository && updates.State == UpdateState.Failed);
        w.OpenBrowser = _ => throw new System.ComponentModel.Win32Exception();
        Click(w.RepositoryPage);
        Assert(w.UpdateStatus.Text.EndsWith(AppRelease.Repository, StringComparison.Ordinal));
        w.OpenBrowser = url => openedPage = url;
        updateFixture.Offline = false;
        updateFixture.Version = SoftwareUpdates.Current;
        await updates.CheckAsync();
        Assert(updates.State == UpdateState.Current && !w.UpdateDot.IsVisible && w.UpdateAction.IsEnabled);
        Snapshot(Path.ChangeExtension(output,"update-current.png"));
        Click(w.UpdateBack);
        Assert(w.Options.IsVisible);
        GlassTheme.SetAppearance(Appearance.Light);
        await Task.Delay(200);
        // Exercise the actual setting against a private, non-startup test key.
        var user = Microsoft.Win32.Registry.CurrentUser;
        try {
            Assert(w.StartupSwitch.IsChecked == false && w.StartupSwitch.IsEnabled);
            w.StartupSwitch.IsChecked = true;
            Click(w.StartupSwitch);
            using var run = user.OpenSubKey(testRoot + @"\Run", true)!;
            Assert((string?)run.GetValue("INOW") == $"\"{testExe}\" --startup");
            Assert(startup.Read().Registered && options.AutoSave);
            using var approval = user.CreateSubKey(testRoot + @"\Explorer\StartupApproved\Run");
            approval.SetValue("INOW", new byte[] { 3, 0, 0, 0 });
            Assert(startup.Read().Hint.Contains("禁用"));
            w.StartupSwitch.IsChecked = false;
            Click(w.StartupSwitch);
            Assert(run.GetValue("INOW") == null && approval.GetValue("INOW") != null);
            var moved = new LoginStartup(testRoot, @"D:\New\INOW.exe");
            Assert(moved.Set(true).Registered && !startup.Read().Registered);
            Assert(startup.Set(true).Registered && !moved.Read().Registered);
            Assert(!startup.Set(false).Registered);
            startup.UpgradeExisting();
            Assert(run.GetValue("INOW") == null);
            approval.DeleteValue("INOW");
            run.SetValue("INPOW", "\"C:\\Test Folder\\通知\\INPOW.exe\" --startup");
            approval.SetValue("INPOW", new byte[] { 3, 0, 0, 0 });
            startup.UpgradeExisting();
            Assert(!startup.Read().Registered && run.GetValue("INPOW") != null);
            approval.DeleteValue("INPOW");
            moved.UpgradeExisting();
            Assert(!moved.Read().Registered && run.GetValue("INPOW") != null);
            startup.UpgradeExisting();
            Assert(startup.Read().Registered && run.GetValue("INPOW") == null);
            Assert(!startup.Set(false).Registered);
            run.SetValue("INOW", "unrelated.exe");
            Assert(!startup.Set(true).Available && (string?)run.GetValue("INOW") == "unrelated.exe");
        } finally {
            user.DeleteSubKeyTree(testRoot, false);
        }
        void ChooseMode(Appearance mode)
        {
            var option = (System.Windows.Controls.RadioButton)w.AppearanceModes.Children[(int)mode];
            option.IsChecked = true;
            Click(option);
            Assert(options.Appearance == mode);
        }
        ChooseMode(Appearance.Dark);
        await Task.Delay(250);
        Assert(GlassTheme.IsDark && ((SolidColorBrush)w.DetailBody.Foreground).Color.R > 180);
        Snapshot(Path.ChangeExtension(output, "dark-settings.png"));
        w.SettingsAuto.IsChecked = false;
        await Task.Delay(220);
        CheckSettingsOutlines(w);
        w.SettingsAuto.IsChecked = true;
        CheckRoundedCorners(root, root, solid:true);
        Click(w.Done);
        await Task.Delay(245);
        w.SetStatus("已收到通知 · 18:42:00",true,17);
        Snapshot(Path.ChangeExtension(output, "dark.png"));
        Assert(w.BatteryFill.Fill == w.FindResource("DangerInk"));
        w.SetStatus("通知通道正常 · 等待新通知",true,64);
        await CheckRowAction("dark-row-action.png");
        Click(w.SelectMode);
        Click(w.SelectAllButton);
        await Task.Delay(170);
        Snapshot(Path.ChangeExtension(output, "dark-batch.png"));
        Click(w.DeleteSelected);
        await Task.Delay(170);
        Snapshot(Path.ChangeExtension(output, "dark-delete.png"));
        Click(w.CancelDelete);
        Click(w.CancelSelection);
        Click(w.RawToggle);
        await Task.Delay(150);
        Snapshot(Path.ChangeExtension(output, "dark-raw.png"));
        Click(w.DetailsToggle);
        Click(w.SettingsButton);
        await Task.Delay(260);
        ChooseMode(Appearance.Light);
        await Task.Delay(200);
        Assert(!GlassTheme.IsDark && ((SolidColorBrush)w.DetailBody.Foreground).Color.R < 100);
        ChooseMode(Appearance.System);
        await Task.Delay(180);
        Snapshot(Path.ChangeExtension(output,"system-settings.png"));
        ChooseMode(Appearance.Light);
        await Task.Delay(180);
        // A layout pass anywhere during the entrance must choose the same patch
        // of wallpaper. Reproduce both ends without relying on animation timing.
        Rect SheetRegion(double offset)
        {
            w.SheetOffset.Y = offset;
            w.SettingsPanel.InvalidateArrange();
            root.UpdateLayout();
            return w.SheetGlass.SampleRegion;
        }
        var entering = SheetRegion(10);
        var resting = SheetRegion(0);
        Assert(!resting.IsEmpty && entering == resting);
        Assert(w.Apps.IsEnabled && w.Rows.IsEnabled && w.SettingsButton.IsEnabled);
        Assert(!w.Apps.IsHitTestVisible && !w.Rows.IsHitTestVisible && w.Done.IsHitTestVisible);
        Assert(before.SequenceEqual(new[] { w.Apps.RenderSize, w.Rows.RenderSize, w.Detail.RenderSize }));
        Click(w.MoreButton);
        Assert(w.Commands.IsVisible);
        await w.Commands.Choose(0);
        await Task.Delay(320);
        Snapshot(Path.ChangeExtension(output, "devices.png"));
        Assert(w.SettingsPanel.ActualHeight < 240);
        Assert(w.SheetGlass.SampleRegion.Height < resting.Height);
        Assert(w.Rows.IsEnabled && !w.Rows.IsHitTestVisible && w.Commands.IsHitTestVisible);
        w.Commands.Back();
        w.Commands.Back();
        Assert(w.Options.IsVisible);
        w.Tint.Value = 0;
        root.UpdateLayout();
        Assert(w.SheetGlass.SampleRegion == resting);
        await Task.Delay(300);
        Snapshot(Path.ChangeExtension(output, "clear.png"));
        Click(w.Done);
        await Task.Delay(240);
        Click(w.SettingsButton);
        await Task.Delay(460);
        Assert(w.Tint.Value == 0 && w.SheetGlass.SampleRegion == resting);
        Snapshot(Path.ChangeExtension(output, "reopened.png"));
        var clear = (LinearGradientBrush)w.FindResource("CardGlass");
        w.Tint.Value = 100;
        var tinted = (LinearGradientBrush)w.FindResource("CardGlass");
        Assert(clear.GradientStops[1].Color.A < tinted.GradientStops[1].Color.A);
        Click((System.Windows.Controls.RadioButton)w.Positions.Children[2]);
        Click((System.Windows.Controls.RadioButton)w.Durations.Children[4]);
        Assert(options.Corner == 3 && options.Seconds == 0 && !changedPrivacy);
        Click((System.Windows.Controls.RadioButton)w.Privacy.Children[2]);
        Assert(options.WeChat == WeChatMode.Full && changedPrivacy);
        Click(w.Done);
        await Task.Delay(245);
        Assert(options.GlassTint == 100);
        w.Tint.Value = GlassTheme.DefaultTint;
        Assert(!w.Sheet.IsVisible && w.Panes.IsHitTestVisible && w.Panes.Effect == null);
        Assert(ReferenceEquals(selected,w.Rows.SelectedItem) && w.Rows.IsHitTestVisible);
        w.Query.Text="🚲";
        Assert(w.Rows.Items.Count == 1 && w.DetailBody.Value == "周六早上八点，湖边集合。☀️");
        w.Query.Text="林晓";
        Assert(w.Rows.Items.Count==7);
        await Task.Delay(100);
        await CheckSelected(1);
        Assert(w.DetailBody.Value == "收到，明天见。");
        Click(w.RawToggle);
        Assert(w.Raw.Text.Contains("com.tencent.xin"));
        await CheckSelected(0);
        Assert(w.Raw.IsVisible && w.Raw.Text == File.ReadAllText(w.SelectedPath!));
        await w.LoadRecords();
        Assert(w.Raw.Text == File.ReadAllText(w.SelectedPath!));
        await Task.Delay(290);
        Snapshot(Path.ChangeExtension(output, "raw.png"));
        w.Query.Text="查询不存在的通知";
        Snapshot(Path.ChangeExtension(output, "empty.png"));
        Assert(!w.Detail.IsVisible && w.Raw.Text == "" && w.SelectedPath == null);
        w.Query.Clear();
        w.Apps.SelectedIndex=1;
        Assert(w.Rows.Items.Count==8);
        w.Apps.SelectedIndex=0;
        w.Auto.IsChecked=false;
        w.Auto.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert(!Capture.AutoSave && !new Capture.Sample([0,0,0,0,1,0,0,0],start).Save());
        w.Auto.IsChecked=true;
        w.Auto.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Write(29);
        await Task.Delay(400);
        Assert(w.Rows.Items.Count==30);
        var initialSize = root.RenderSize;
        w.Width = w.MinWidth;
        w.Height = w.MinHeight;
        await Task.Delay(150);
        w.SetStatus("已订阅 · 等待新通知",true,100);
        Snapshot(Path.ChangeExtension(output, "small.png"));
        Assert(w.BatteryText.Text == "100%" && w.BatteryFill.Width == 18.5 && w.BatteryFill.Fill == w.FindResource("StatusInk"));
        var fullLabel = new System.Windows.Controls.TextBlock {
            Text = w.StatusText.Text, FontSize = w.StatusText.FontSize, FontFamily = w.StatusText.FontFamily
        };
        fullLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert(w.StatusText.ActualWidth >= fullLabel.DesiredSize.Width);
        await CheckRowAction("small-row-action.png");
        CheckWindowShape(w);
        var narrowEdges = CardEdges(true);
        Assert(narrowEdges.right - narrowEdges.left < edges.right - edges.left);
        w.Query.Text = "🚲";
        Assert(CardEdges(false) == narrowEdges);
        w.Query.Clear();
        Assert(CardEdges(true) == narrowEdges);
        Click(w.SelectMode);
        Assert(w.BatchBar.IsVisible && !w.DeleteSelected.IsEnabled && w.Rows.SelectedItems.Count == 0);
        w.Rows.SelectedItems.Add(w.Rows.Items[0]);
        w.Rows.SelectedItems.Add(w.Rows.Items[2]);
        await Task.Delay(180);
        Assert(w.Detail.DataContext == w.Rows.Items[2] && w.DeleteSelected.IsEnabled);
        Snapshot(Path.ChangeExtension(output, "batch.png"));
        Click(w.DeleteSelected);
        await Task.Delay(180);
        Assert(w.DeleteDialog.IsVisible && w.DeleteTitle.Text.Contains("2"));
        Snapshot(Path.ChangeExtension(output, "delete.png"));
        Click(w.CancelDelete);
        Assert(w.Rows.SelectedItems.Count == 2 && HistoryEntry.Load().Count == 30);
        Click(w.CancelSelection);
        Assert(w.Rows.SelectedItems.Count == 1 && w.ListHeader.IsVisible);
        Click(w.SettingsButton);
        root.UpdateLayout();
        Assert(w.SettingsScroll.ScrollableHeight > 0);
        Assert(w.SheetGlass.SampleRegion.Width > resting.Width);
        Click(w.Done);
        await Task.Delay(245);
        w.Opacity = 0;
        // An off-screen long row can leave a maximized arrange slot in the
        // recycling panel. Verify the visible cards before any further scroll.
        listScroll.ScrollToVerticalOffset(173);
        await Task.Delay(120);
        CheckVisibleRows();
        var sizes = new System.Collections.Generic.List<Size>();
        root.SizeChanged += (_,e) => sizes.Add(e.NewSize);
        int suppressed = 0;
        w.StateChanged += (_,_) => { if (w.SuppressingZoomAnimation) suppressed++; };
        for (int i = 0; i < 3; i++) {
            if (i == 1) {
                w.Width = initialSize.Width;
                w.Height = initialSize.Height;
                await Task.Delay(150);
            }
            var normal = root.RenderSize;
            sizes.Clear();
            Click(w.Zoom);
            await Task.Delay(240);
            Assert(w.WindowState == WindowState.Maximized && root.Clip == null);
            Assert(!w.SuppressingZoomAnimation && suppressed == 2*i+1);
            Assert(sizes.All(s => s.Width >= normal.Width && s.Height >= normal.Height));
            if (i == 2) {
                listScroll.ScrollToVerticalOffset(780);
                await Task.Delay(120);
            }
            CheckVisibleRows();
            var offset = listScroll.VerticalOffset;
            Click(w.Zoom);
            await Task.Delay(240);
            Assert(w.WindowState == WindowState.Normal && root.Clip is StreamGeometry);
            Assert(!w.SuppressingZoomAnimation && suppressed == 2*i+2);
            Assert(root.RenderSize == normal);
            CheckVisibleRows();
            Assert(Math.Abs(listScroll.VerticalOffset - offset) <= 1);
            Assert(sizes.All(s => s.Width >= normal.Width && s.Height >= normal.Height));
            CheckWindowShape(w);
        }
        listScroll.ScrollToTop();
        // Compositor transforms must not drive a WPF layout pass per frame.
        var work = SystemParameters.WorkArea;
        if (SystemParameters.ClientAreaAnimation && SystemParameters.MinimizeAnimation &&
            work.Width > w.MinWidth + 100 && work.Height > w.MinHeight + 100) {
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            w.Left = work.Left + 37;
            w.Top = work.Top + 45;
            await Task.Delay(120);
            var startSize = root.RenderSize;
            async Task CheckTaskbar(WindowState expected)
            {
                const int WS_CAPTION = 0x00C00000;
                var hwnd = new WindowInteropHelper(w).Handle;
                var size = root.RenderSize;
                var origin = root.PointToScreen(new Point());
                Click(w.MinimizeButton);
                await Task.Delay(320);
                Assert(w.WindowState == WindowState.Minimized && !w.SuppressingZoomAnimation);
                Assert((GetStyle(hwnd, -16) & WS_CAPTION) == WS_CAPTION);
                SystemCommands.RestoreWindow(w);
                await Task.Delay(350);
                Assert(w.WindowState == expected && !w.SuppressingZoomAnimation);
                Assert((GetStyle(hwnd, -16) & WS_CAPTION) == 0);
                Assert(root.RenderSize == size && root.PointToScreen(new Point()) == origin);
                if (expected == WindowState.Normal) CheckWindowShape(w);
                else Assert(root.Clip == null);
            }
            foreach (bool expand in new[] { true, false }) {
                sizes.Clear();
                sizes.Add(root.RenderSize);
                Click(w.Zoom);
                await Task.Delay(550);
                Assert(!w.SuppressingZoomAnimation && root.Margin == default(Thickness));
                Assert(w.WindowState == (expand ? WindowState.Maximized : WindowState.Normal));
                Assert(sizes.Count == 2);
                for (int i = 1; i < sizes.Count; i++) {
                    var from = sizes[i-1];
                    var to = sizes[i];
                    Assert(expand ? to.Width >= from.Width && to.Height >= from.Height
                                  : to.Width <= from.Width && to.Height <= from.Height);
                }
                await CheckTaskbar(w.WindowState);
            }
            Assert(root.RenderSize == startSize);
            CheckWindowShape(w);
        }
        async Task ConfirmDelete()
        {
            Click(w.ConfirmDelete);
            for (int i = 0; i < 100 && !w.ConfirmDelete.IsEnabled; ++i) await Task.Delay(20);
            Assert(w.ConfirmDelete.IsEnabled);
        }
        w.Rows.SelectedIndex = 1;
        var single = w.SelectedPath!;
        var neighbor = (HistoryEntry)w.Rows.Items[2];
        Click(w.RawToggle);
        Click(w.DeleteCurrent);
        await ConfirmDelete();
        Assert(!w.DeleteDialog.IsVisible && !File.Exists(single) && w.SelectedPath == neighbor.Path);
        Assert(w.Raw.Text == File.ReadAllText(neighbor.Path) && !File.ReadAllText(Capture.Summary).Contains("周末骑行"));
        w.Query.Text = "林晓";
        Click(w.SelectMode);
        Click(w.SelectAllButton);
        var picked = w.Rows.Items.Cast<HistoryEntry>().ToArray();
        Assert(picked.Length == 7 && w.Rows.SelectedItems.Count == 7);
        await w.LoadRecords();
        Assert(w.Rows.SelectedItems.Count == 7);
        Click(w.DeleteSelected);
        var latest = Write(32);
        await Task.Delay(350);
        Assert(w.Rows.Items.Count == 8 && w.Rows.SelectedItems.Count == 7);
        await ConfirmDelete();
        Assert(w.Rows.Items.Count == 1 && picked.All(x => !File.Exists(x.Path)));
        Assert(HistoryEntry.Load().Count == 23 && w.Rows.SelectedItems.Count == 1);
        var survivor = w.SelectedPath!;
        using (var locked = File.Open(survivor, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            Click(w.DeleteCurrent);
            await ConfirmDelete();
            Assert(w.DeleteDialog.IsVisible && !w.ConfirmDelete.IsVisible && File.Exists(survivor));
            Click(w.CancelDelete);
        }
        Click(w.DeleteCurrent);
        await ConfirmDelete();
        Assert(!latest.Save() && !File.Exists(survivor) && w.Rows.Items.Count == 0 && !w.Detail.IsVisible);
        w.Query.Clear();
        Click(w.SelectMode);
        Click(w.SelectAllButton);
        Click(w.DeleteSelected);
        await ConfirmDelete();
        await w.LoadRecords();
        Assert(w.Rows.Items.Count == 0 && HistoryEntry.Load().Count == 0 && w.Apps.Items.Count == 1);
        Assert(!File.ReadAllText(Capture.Summary).Contains("原始文件  ") && !w.SelectMode.IsEnabled);
        var many = Enumerable.Range(0, 2001)
            .Select(i => new HistoryEntry(i.ToString(), DateTime.Today, "", "测试", "", "", "", false, false, 4)).ToArray();
        w.Rows.ItemsSource = many;
        Click(w.SelectMode);
        int selectionEvents = 0;
        w.Rows.SelectionChanged += (_,_) => selectionEvents++;
        w.Rows.RestoreSelection(many.Skip(1));
        Assert(w.Rows.SelectedItems.Count == 2000 && !w.Rows.SelectedItems.Contains(many[0]) && selectionEvents == 1);
        w.Close();
    }

    static async Task Privacy()
    {
        Assert(new Settings().WeChat == WeChatMode.Sender);
        int reads = 0;
        string app = "com.tencent.xin";
        string title = "林晓";
        Task<string[]?> Read(byte[] command, int count)
        {
            ++reads;
            if (count is 1 or 2) {
                byte[] expected = count == 1 ? [0, 42, 0, 0, 0, 0] : [0, 42, 0, 0, 0, 0, 1, 192, 0];
                Assert(command.SequenceEqual(expected));
                byte[] name = Encoding.UTF8.GetBytes(app);
                byte[] packet = [..command[..5], 0, (byte)name.Length, 0, ..name];
                if (count == 2) {
                    var text = Encoding.UTF8.GetBytes(title);
                    packet = [..packet, 1, (byte)text.Length, 0, ..text];
                    Assert(Protocol.Decode(packet[..^1], command[..5], 2) == null);
                }
                return Task.FromResult(Protocol.Decode(packet, command[..5], count));
            }
            Assert(count == 4 && command.SequenceEqual(Protocol.Request(42)));
            return Task.FromResult<string[]?>([app, "姓名", "群名", "消息内容"]);
        }
        var sender = await Protocol.Fetch(42, WeChatMode.Sender, Read);
        Assert(reads == 1 && sender is ["com.tencent.xin", "林晓", "", ""]);
        foreach (var ambiguous in new[] { "", "微信", "林晓：测试内容", "林晓\n测试内容", "登录提醒", "你收到了一条新消息" }) {
            title = ambiguous;
            var fallback = await Protocol.Fetch(42, WeChatMode.Sender, Read);
            Assert(fallback is ["com.tencent.xin", "收到一条新消息", "", ""]);
        }
        Assert(reads == 7);
        reads = 0;
        var masked = await Protocol.Fetch(42, WeChatMode.Hidden, Read);
        Assert(reads == 1 && masked is ["com.tencent.xin", "收到一条新消息", "", ""]);
        var full = await Protocol.Fetch(42, WeChatMode.Full, Read);
        Assert(reads == 2 && full is [_, "姓名", "群名", "消息内容"]);
        app = "com.apple.mobilemail";
        var mail = await Protocol.Fetch(42, WeChatMode.Sender, Read);
        Assert(reads == 4 && mail is [_, "姓名", "群名", "消息内容"]);
        app = "";
        Assert(await Protocol.Fetch(42, WeChatMode.Sender, Read) == null && reads == 5);
    }
    static void CheckVerificationCodes()
    {
        // Synthetic grammar and distractor variants. Never log notification text or actual codes.
        const string sms = "com.apple.MobileSMS";
        var failures = new System.Collections.Generic.List<int>();
        int count = 0;
        void Case(string? expected, string text, string sender = "106900001", string bundle = sms, string subtitle = "")
        {
            count++;
            if (NoticeActions.Read(sender, subtitle, text, bundle).Code != expected) failures.Add(count);
        }
        Case("012345", "012345 是你本次的登录验证码。");
        Case("0421", "【服务】动态密码为 0421，请勿告知他人。");
        Case("000086", "【服务】000086，5分钟内有效。");
        Case("765432", "765432，请勿将此号码透露给其他人。");
        Case("000129", "请输入 000129 完成登录。");
        Case("938274", "938274 用于绑定手机，切勿转发。");
        Case("321468", "【账户】正在重置密码，请在页面输入 321468。");
        Case("735802", "登录时请填写以下数字：735802，五分钟内有效。");
        Case("881027", "【账户】881027，请在10分钟内完成验证。");
        Case("013549", "【服务】０１\u200B３\u202f５４９，请勿泄露。");
        Case("523412", "【通知】5 2 3 4 1 2 是你的安全码");
        Case("123456", "本次登录，输入 12 34 56 继续。");
        Case("192847", "您的驗證碼為【１９２８４７】。");
        Case("aB23Cd", "OTP: ａＢ２３Ｃｄ.");
        Case("932517", "932-517 is your Example code. Never share it.");
        Case("099007", "Use 099007 to sign in to your account.");
        Case("247800", "Enter 247800 to verify your phone number.");
        Case("000038", "Your Example sign-in code is 000038. Expires in 5 minutes.");
        Case("834753", "834753 is your one-time password.");
        Case("194053", "Your code: 194‑053");
        Case("301957", "登录时使用以下数字\n@example.com #301957");
        Case("208003", "动态口令 208003，10 分钟内有效。\n@example.com #208003");
        Case("024567", "024567", "123456");
        Case("012367", "【服务】012367", "10086", "com.apple.mobilesms");
        Case("654321", "654321，10分钟内有效。", "服务", "com.apple.mobilemail", "登录验证码");
        Case("547891", "请在五分钟内登录。", "安全码: 547891", "com.apple.mobilemail");
        Case("720235", "尾号 1234 的账户正在登录。您的动态口令是 720235，客服电话 95555。");
        Case("612803", "【服务】订单编号 20260318，金额 1299.00 元，确认码 612803。");
        Case("736221", "【服务】验证码：736221，客服电话：400-888-8899，请勿泄露。");
        Case("005184", "请使用 005184 登录，5分钟内有效。订单号 456732。");
        Case("035100", "验证码 035100，2026-06-30 过期。不要告诉他人。");
        Case("12345678", "短信校验码（1234 5678）");
        Case("8430", "【服务】8430，切勿告诉他人。");
        Case("515913", "您的验证码是515913，请访问 https://example.com/verify?otp=806700。");
        Case("133116", "登录用 133116，5 分钟内有效。请勿泄露。", "发件人", "com.apple.mobilemail");
        Case("172691", "您正在登录，172691，5分钟内有效。");
        Case("615935", "请输入615935完成验证，尾号4321。");
        Case("279831", "Use 279831 for login. Ref: 881215.");
        Case("012345", "您的登录验证码是012345，验证码012345请勿转发。");
        const string chat = "com.tencent.xin";
        Case("012345", "012345", "朋友", chat);
        Case("0012", "给你：0012", "朋友", chat);
        Case("001231", "001231 https://example.com", "朋友", chat);
        Case("INOWDEMO0123", "INOWDEMO0123", "朋友", chat);
        Case("DemoOnlyExample0123456789", "DemoOnlyExample0123456789", "朋友", chat);
        Case("sk-DemoOnlyExample0123456789", "sk-DemoOnlyExample0123456789", "朋友", chat);
        Case("006721", "验证码 006721 https://example.com", "朋友", chat);
        Case(null, "订单号 123456", "朋友", chat);
        Case(null, "明早见", "验证码 123456", chat);
        Case(null, "2026", "朋友", chat);
        Case(null, "https://example.com/?api_key=NotARealCredential000", "朋友", chat);
        Case("Demo_Only-Example002", "API Key: Demo_Only-Example002", "朋友", chat);
        Case("ABCD-EFGH-0012", "ABCD-EFGH-0012", "朋友", chat);
        Case("XyZ12345", "CDK：XyZ12345", "朋友", chat);
        Case(null, "密钥: TestOnly_ABCDE1234，CDK：XyZ12345", "朋友", chat);
        Case(null, "密钥: TestOnly_ABCDE1234…", "朋友", chat);
        Case(null, "密钥: TestOnly_ABCDE1234", "其他", sms);
        Case(null, "你好，明天见", "123456");
        Case(null, "你收到了一条新消息", "验证码 012345");
        Case(null, "验证码 125628，第二个验证码 602103。");
        Case(null, "请输入 123456 或 654321 完成登录。");
        Case(null, "手机号 138 1234 5678，验证码 5 分钟内有效。");
        Case(null, "验证码 13812345678");
        Case(null, "动态密码：123456789");
        Case(null, "验证码 1234…");
        Case(null, "登录通知：账户尾号 1818。请勿泄露验证码。");
        Case(null, "【银行】登录时间2026-03-04，余额 3256.40 元，请勿透露验证码。");
        Case(null, "【快递】取件码 634125，10分钟内有效，切勿泄露。");
        Case(null, "【优惠】优惠码 249811，10分钟内有效。");
        Case(null, "Your discount code is 112233.");
        Case(null, "邮编：213000。验证码将在一分钟后发送。");
        Case(null, "【服务】您的订单 123456 已完成。");
        Case(null, "10086 提醒您，任何人索取验证码都不要告诉他人。");
        Case(null, "订单 https://example.com/?code=373737。");
        Case(null, "【提醒】123456元，请勿泄露。");
        Case(null, "验证码 2026/01/01");
        Case(null, "验证码 2026年3月发出。");
        Case(null, "验证码请在 5mins 内使用。");
        Case(null, "验证码已通过邮件发送至 user1234@example.com。");
        Case(null, "点击登录，验证码在下一条短信中，客服电话 12345。");
        Case(null, "登录提醒，设备 iPhone15，5分钟内有效。");
        Case(null, "尾号1294的卡片消费 9999 元，请勿泄漏密码。");
        Case(null, "您的验证码 1234" + new string('5', 1024));
        Case(null, new string(' ', 1012) + "OTP: 12345");
        Case(null, "验证码：123456 或 654321。");
        Case(null, "登录码 123456、554321，五分钟内有效。");
        Case(null, "Your one-time code: 134578 or 765438.");
        Case(null, "【10086】温馨提醒您，请勿将验证码告知他人。");
        Case(null, "96110 是反诈热线，切勿向陌生人透露验证码。");
        Case("321765", "登录验证：321765。");
        Case("078124", "【服务】078124，078124，5分钟内有效。");
        Case("098123", "验证码：098123，1000元以上需额外验证。");
        Case("057198", "登录验证码：057198，2026年12月31日前有效。");
        Case("399014", "399014，您的登录验证码。");
        Case("091221", "091221, your sign-in code.");
        Case("043208", "临时密码：043208，5mins 内有效。");
        Case(null, "123456 is your discount code.");
        Case(null, "123456 是您的取件码。");
        foreach (var (raw, code) in new[] { ("0001","0001"), ("72859","72859"), ("０３２６８１","032681"),
            ("055-209","055209"), ("9882 6720","98826720"), ("8401927","8401927"), ("A7bc0X","A7bc0X") }) {
            foreach (var message in new[] { $"验证码：{raw}", $"{raw} 是您的登录验证码。", $"动态密码为【{raw}】。",
                $"Your security code is {raw}.", $"Enter {raw} to verify your account.", $"{raw} is your Example code." }) {
                Case(code, message);
                Case(code, $"尾号 2961，订单号 563810。{message} 有效期5分钟，请勿透露。");
            }
        }
        if (failures.Count > 0)
            throw new InvalidOperationException($"Code parser failures in {count} cases: {string.Join(',', failures)}");
    }
    static void CheckBaseline(EmojiText body, QuickActions q)
    {
        double Baseline(System.Windows.Controls.TextBlock label) => label.TranslatePoint(new Point(0,label.BaselineOffset),body).Y;
        double Mid(FrameworkElement e) => e.TranslatePoint(new Point(0,e.ActualHeight / 2),body).Y;
        Assert(Math.Abs(body.BaselineOffset - Baseline(q.CopyLabel)) < .65);
        Assert(Math.Abs(Baseline(q.CopyLabel) - Baseline(q.FeedbackLabel)) < .1);
        Assert(Math.Abs(Mid(q.CopyGlyph) - Mid(q.Tick)) < .5);
    }

    static void CheckTextAlignment(string file)
    {
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen()) {
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(25,31,55)), null, new Rect(0,0,320,176));
            for (int i = 0; i < 4; i++) {
                var p = new Popup(new(-1,"信息","测试",""),8);
                var q = p.Actions;
                var b = p.Body;
                if (i >= 2) {
                    q.Attach(b);
                    b.LineHeight = 25;
                    b.LineStackingStrategy = LineStackingStrategy.MaxHeight;
                    b.FontSize = 15;
                }
                q.Set("测试","","验证码：012345，5 分钟内有效。","com.tencent.xin");
                if (i % 2 == 1) {
                    q.Copy = _ => Task.FromResult(true);
                    q.CopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
                p.CanvasRoot.Measure(new Size(402, double.PositiveInfinity));
                p.CanvasRoot.Arrange(new Rect(p.CanvasRoot.DesiredSize));
                p.CanvasRoot.UpdateLayout();
                var target = (ContinuousBorder)q.CopyButton.Template.FindName("Selection", q.CopyButton);
                target.Background = (Brush)p.FindResource("InlineHover");
                Assert(target.BorderBrush == null && target.BorderThickness == new Thickness(0));
                Assert(q.CopyButton.FocusVisualStyle == q.CopyButton.FindResource("TextActionFocus"));
                p.CanvasRoot.UpdateLayout();
                CheckBaseline(b,q);
                var source = new Rect(b.TranslatePoint(new Point(),p.CanvasRoot),b.RenderSize);
                g.DrawRectangle(new VisualBrush(p.CanvasRoot) { AutoLayoutContent=false, ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=source },null,new Rect(16, 10 + i*43, source.Width, source.Height));
            }
        }
        foreach (double scale in new[] {1,1.25,1.5,2,3}) {
            var image = new RenderTargetBitmap((int)(320*scale), (int)(176*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            image.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(Path.ChangeExtension(file,$"baseline{scale*100}.png"));
            png.Save(output);
        }
    }
    static void CheckActionGap(FrameworkElement root, QuickActions actions)
    {
        var copy = actions.CopyButton;
        var link = actions.LinkButton;
        Assert(copy.ActualWidth > 0 && link.ActualWidth > 0);
        Point lower = copy.TranslatePoint(new Point(0, copy.ActualHeight), root);
        Point upper = link.TranslatePoint(new Point(), root);
        Assert(upper.Y - lower.Y >= 8);
        DependencyObject? Hit(Point point) => root.IsVisible
            ? root.InputHitTest(point) as DependencyObject
            : VisualTreeHelper.HitTest(root, point)?.VisualHit;
        foreach (var button in new[] { copy, link }) {
            Point center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), root);
            var hit = Hit(center);
            if (hit == null || !(hit == button || button.IsAncestorOf(hit)))
                throw new InvalidOperationException($"Missed {button.Name} at {center}, hit {hit?.GetType().Name}, visible {root.IsVisible}.");
        }
        double right = Math.Max(lower.X + copy.ActualWidth, upper.X + link.ActualWidth);
        for (double x = Math.Min(lower.X, upper.X); x <= right; x += 3)
            for (double y = upper.Y - 7; y < upper.Y; y++) {
                var hit = Hit(new Point(x, y));
                Assert(hit == null || (hit != copy && hit != link && !copy.IsAncestorOf(hit) && !link.IsAncestorOf(hit)));
            }
    }
    static void CheckActions(string file)
    {
        CheckVerificationCodes();
        static NoticeActions Read(string text) => NoticeActions.Read("", "", text);
        Assert(Read("【测试】您的短信验证码为 ００１３２５，5 分钟内有效").Code == "001325");
        Assert(Read("验证码：Aa7b").Code == "Aa7b");
        Assert(NoticeActions.Read("10086", "", "验证码：012345").Code == "012345");
        Assert(Read("G-023951 is your Google verification code.").Code == "023951");
        Assert(Read("Your one-time password is 124 567.").Code == "124567");
        Assert(Read("3333 为您的登录验证码").Code == "3333");
        Assert(Read("验证码：135790，验证码：1234").Code == null);
        Assert(Read("验证码：13912345678").Code == null);
        Assert(Read("订单 012345，￥1234.50，验证码请勿泄露。").Code == null);
        Assert(Read("https://example.com/?OTP=032145").Code == null);
        Assert(Read("验证码：123456，详情 www.example.com。").Links.Single().Address.Scheme == "https");
        Assert(Read("请访问:t.cn/abc").Links.Single().Warning.Length > 0);
        Assert(Read("地址:https://example.com/a").Links.Single().Address.Host == "example.com");
        Assert(Read("联系 user@example.com 或 example.com/path").Links.Single().Address.AbsolutePath == "/path");
        Assert(Read("https://example.com/?next=https%3A%2F%2Fother.example").Links.Single().Warning.Length > 0);
        Assert(Read("502436 是你的 Apple ID 验证码").Code == "502436");
        foreach (string unsafeLink in new[] {
            "file:///C:/test", "javascript:alert(1)", "ms-settings:privacy", "ftp://example.com",
            "http://127.1", "https://[::1]", "http://2130706433", "http://0x7f000001",
            "http://localhost", "https://test.local", "https://trusted.example@malicious.example",
            "https://@malicious.example", "https://trusted.example\\@bad.example",
            "https://bad\u202e.example", "https://trusted.example%2ebad.example",
            "https://example.com/path…", "https://example.com/path...", "http://example.com:99999/",
            new string(' ', 1010) + "https://test.example"
        }) Assert(Read(unsafeLink).Links.Length == 0);
        Assert(Read("https://例子.测试/").Links.Single() is { Warning.Length: > 0, Address.Host: "xn--fsqu00a.xn--0zwm56d" });
        Assert(Read("https://example.com:8080/").Links.Single().Warning.Length > 0);
        Assert(Read("http://example.com").Links.Single().Warning.Length > 0);
        var links = Read("请看 (https://accounts.example.com/a(b)?q=2#test)，https://bit.ly/demo。https://bit.ly/demo").Links;
        Assert(links.Length == 2 && links[0].Address.AbsoluteUri == "https://accounts.example.com/a(b)?q=2#test");
        static void Click(System.Windows.Controls.Button button) =>
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        string? copied = null;
        var popup = new Popup(new(-9,"信息","登录通知","验证码为 000012"), 5);
        var stacked = new Popup(new(31,"微信","林晓","早上好",4,"com.tencent.xin"), 5);
        var second = new Notice(32,"微信","林晓","012345",4,"com.tencent.xin");
        Assert(stacked.CanGroup(second, FoldMode.Sender, 5));
        Assert(!stacked.CanGroup(second with { Title = "苏宁" }, FoldMode.Sender, 5));
        Assert(stacked.CanGroup(second with { Title = "苏宁" }, FoldMode.Application, 5));
        stacked.SetNotice(second, 5);
        Assert(stacked.Holds(31) && stacked.Holds(32) && stacked.Layers.Count == 2);
        Click(stacked.StackToggle);
        Assert(stacked.OlderItems.Children.Count == 1);
        Assert(((ToastFace)((StackReveal)stacked.OlderItems.Children[0]).Child).Body.Value == "早上好");
        Assert(stacked.Id == 32 && stacked.Body.Value == "012345");
        Click(stacked.LessButton);
        stacked.RemoveMember(31);
        Assert(stacked.Id == 32 && stacked.StackToggle.Visibility == Visibility.Collapsed);
        var actions = popup.Actions;
        // A failed retry from an older click must not replace a newer success.
        var pendingCopy = new TaskCompletionSource<bool>();
        actions.Copy = _ => pendingCopy.Task;
        Click(actions.CopyButton);
        actions.Copy = text => { copied = text; return Task.FromResult(true); };
        Assert(copied == null && actions.LinkSlot.Parent == null);
        Click(actions.CopyButton);
        pendingCopy.SetResult(false);
        Assert(copied == "000012" && actions.FeedbackLabel.Text == "已复制" && actions.Feedback.Opacity == 1);
        Assert(actions.Tick.Visibility == Visibility.Visible && actions.Retry.Visibility == Visibility.Hidden);
        actions.Copy = _ => Task.FromResult(false);
        Click(actions.CopyButton);
        Assert(actions.FeedbackLabel.Text == "请重试" && actions.Retry.Visibility == Visibility.Visible);
        actions.Copy = text => { copied = text; return Task.FromResult(true); };
        popup.SetNotice(new(-9, "信息", "10086", "【测试】００７ １２６，五分钟内有效。", 4, "com.apple.MobileSMS"), 5);
        Assert(actions.CopyButton.ToolTip as string == "复制验证码 007126" && copied == "000012" && actions.Feedback.Opacity == 0);
        Assert(!actions.HasOverflow && actions.CopyLabel.Text == "007126");
        Click(actions.CopyButton);
        Assert(copied == "007126");
        popup.SetNotice(new(-9,"信息","更新","不含验证码的通知"), 5);
        Assert(actions.Visibility == Visibility.Collapsed && actions.CopyLabel.Text == "");
        var longSms = new Notice(-9, "信息", "验证", new string('文', 108) + "验证码 012345，详情 https://example.com/login");
        popup.SetNotice(longSms, 5);
        Assert(actions.HasOverflow && popup.Body.Value == longSms.Message && popup.Body.MaxHeight == 22);
        Assert(actions.Overflow.Children.Count == 2);
        popup.SetNotice(new(-9, "信息", "验证码 012345", "订单 0123456789"), 5);
        Assert(actions.HasOverflow && popup.Body.Text == "订单 0123456789");
        var repeat = new Notice(-9, "信息", "更新", "☕ 验证码 012345，详情 https://example.com");
        for (int i = 0; i < 3; i++) {
            popup.SetNotice(repeat, 5);
            Assert(actions.HasOverflow && popup.Body.Value == repeat.Message);
            Assert(popup.Body.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Count() == 2);
        }
        popup.SetNotice(new(-9,"信息","更新","普通通知"), 5);
        Assert(popup.Body.Text == "普通通知" && actions.CopySlot.Parent == null && actions.LinkSlot.Parent == null);
        Uri? launched = null;
        var review = new LinkPreview(links) { Browse = uri => { launched = uri; return Task.FromResult(true); } };
        Assert(review.Host.Text == "accounts.example.com" && review.Open.IsEnabled);
        Click(review.Next);
        Assert(!review.Open.IsEnabled && review.Host.Text == "bit.ly");
        Click(review.Open);
        Assert(launched == null);
        review.Acknowledge.IsChecked = true;
        Assert(review.Open.IsEnabled);
        Click(review.Previous);
        Click(review.Next);
        Assert(!review.Open.IsEnabled && review.Acknowledge.IsChecked == false);
        void RenderReview(LinkPreview window, string suffix, double scale = 1)
        {
            var sheet = window.Sheet;
            sheet.Measure(new Size(window.Width, double.PositiveInfinity));
            sheet.Arrange(new Rect(0, 0, window.Width, sheet.DesiredSize.Height));
            sheet.UpdateLayout();
            Assert(window.Open.ActualHeight == window.Cancel.ActualHeight && window.Open.ActualHeight == 42);
            Assert(window.Host.ActualWidth < window.Width && window.Address.ActualWidth < window.Width);
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(window.Width * scale),
                (int)Math.Ceiling(sheet.DesiredSize.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var output = File.Create(Path.ChangeExtension(file, suffix));
            png.Save(output);
        }
        RenderReview(review, "links.png");
        var plain = new LinkPreview([links[0]]);
        RenderReview(plain, "link-single.png");
        Assert(plain.Warning.Visibility == Visibility.Collapsed && plain.Pager.Visibility == Visibility.Collapsed);
        plain.Close();
        GlassTheme.SetAppearance(Appearance.Dark);
        var dark = new LinkPreview(links);
        Click(dark.Next);
        dark.Acknowledge.IsChecked = true;
        RenderReview(dark, "links-dark.png", 1.25);
        Assert(dark.Open.IsEnabled && dark.Host.Text == "bit.ly");
        dark.Close();
        var longUri = "https://" + new string('a', 60) + ".example.com/" + new string('b', 700);
        var longReview = new LinkPreview(Read(longUri).Links);
        RenderReview(longReview, "link-long.png");
        Assert(longReview.UrlScroll.ScrollableHeight > 0 && longReview.Address.Text == longUri);
        longReview.Close();
        GlassTheme.SetAppearance(Appearance.Light);
        Click(review.Previous);
        Click(review.Open);
        Assert(launched?.AbsoluteUri == links[0].Address.AbsoluteUri);
        review.Close();
        popup.Close();
    }

    public static int Run(string file, Notice[] samples)
    {
        try {
            Privacy().GetAwaiter().GetResult();
            Task.Run(ReleaseFixture.Check).GetAwaiter().GetResult();
            CheckActions(file);
            Assert(Protocol.ShouldFetch(0, 0) && Protocol.ShouldFetch(1, 0));
            Assert(!Protocol.ShouldFetch(2, 0) && !Protocol.ShouldFetch(0, 4));
            Assert(!Protocol.ShouldFetch(1, 5));
            var cmd = Protocol.Request(0x12345678);
            Assert(cmd.SequenceEqual(new byte[] {0,120,86,52,18,0,1,192,0,2,192,0,3,0,4}));
            var header = cmd[..5];
            byte[] date = Encoding.ASCII.GetBytes("20261229T010803");
            Assert(Protocol.Decode([..header, 5, 15, 0, ..date], header, 1, 5) is ["20261229T010803"]);
            string[] values = ["com.tencent.xin", "林晓", "", "带杯咖啡 ☕"];
            byte[] data = header;
            for (byte i = 0; i < values.Length; i++) {
                var field = Encoding.UTF8.GetBytes(values[i]);
                data = [..data, i, (byte)field.Length, 0, ..field];
            }
            for (int i = 0; i < data.Length; i++) Assert(Protocol.Decode(data[..i], header, 4) == null);
            Assert(Protocol.Decode(data, header, 4)!.SequenceEqual(values));
            var capture = new Capture.Sample([0, 0, 4, 2, 120, 86, 52, 18], DateTimeOffset.Now);
            int end = 11 + Encoding.UTF8.GetByteCount(values[0] + values[1]);
            capture.Add(cmd[..9], data[..end], values[..2]);
            var json = capture.Json();
            Assert(json.Contains("林晓") && json.Contains("305419896") && !json.Contains("咖啡")
                && json.Contains(Convert.ToHexString(data[..end])) && !json.Contains(Convert.ToHexString(data)));
            byte[] app = [1, 65, 0];
            Assert(Protocol.Decode([..app, 0, 1, 0, 88], app, 1)![0] == "X");

            var cards = samples.Select(n => new Popup(n, 8)).ToArray();
            void RenderCards(string path)
            {
                var visual = new DrawingVisual();
                double y = 10;
                using (var g = visual.RenderOpen()) {
                    g.DrawRectangle((Brush)cards[0].FindResource("Sky"), null, new Rect(0, 0, 430, 590));
                    foreach (var card in cards) {
                        var root = card.CanvasRoot;
                        root.UpdateLayout();
                        root.InvalidateMeasure();
                        root.Measure(new Size(402, double.PositiveInfinity));
                        var size = root.DesiredSize;
                        root.Arrange(new Rect(0, 0, 402, size.Height));
                        root.UpdateLayout();
                        Assert(size.Height > 80 && size.Height < (card.Older.Visibility == Visibility.Visible ? 600 : 200));
                        g.DrawRectangle(new VisualBrush(root) { AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute,
                            Viewbox = new Rect(0, 0, 402, size.Height) }, null, new Rect(14, y, 402, size.Height));
                        y += size.Height - 16;
                    }
                }
                var bmp = new RenderTargetBitmap(860, (int)(2 * (y + 22)), 192, 192, PixelFormats.Pbgra32);
                bmp.Render(visual);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var output = File.Create(path);
                png.Save(output);
            }
            RenderCards(file);
            cards[0] = new Popup(new(-1, "信息", "登录验证", "验证码 012345，五分钟内有效。详情 https://accounts.example.com/login", 4), 8);
            RenderCards(Path.ChangeExtension(file, "actions.png"));
            var actionCard = cards[0];
            var defaultSize = actionCard.Bubble.RenderSize;
            var hintX = actionCard.Actions.LinkButton.TranslatePoint(new Point(12, 0), actionCard.CanvasRoot).X;
            Assert(actionCard.Actions.HasOverflow && actionCard.Actions.CopyButton.Foreground == actionCard.Body.Foreground);
            CheckActionGap(actionCard.CanvasRoot, actionCard.Actions);
            actionCard.RevealActions(true);
            RenderCards(Path.ChangeExtension(file, "actions-open.png"));
            Assert(actionCard.Actions.LinkButton.Foreground == actionCard.Body.Foreground && actionCard.Bubble.RenderSize == defaultSize);
            double linkX = actionCard.Actions.LinkButton.TranslatePoint(new Point(), actionCard.CanvasRoot).X;
            Assert(hintX >= linkX && hintX <= linkX + actionCard.Actions.LinkButton.ActualWidth);
            Assert(actionCard.Actions.LinkButton.TranslatePoint(new Point(), actionCard.CanvasRoot).Y >
                actionCard.Pin.TranslatePoint(new Point(0,actionCard.Pin.ActualHeight),actionCard.CanvasRoot).Y);
            actionCard.RevealActions(false);
            GlassTheme.SetAppearance(Appearance.Dark);
            cards[1] = new Popup(new(-2, "信息", "账号验证", "验证码：WWWWWWW9，https://example.com/a https://example.com/b", 4), 8);
            RenderCards(Path.ChangeExtension(file, "actions-dark.png"));
            Assert(cards[1].Actions.HasOverflow && cards[1].Actions.LinkButton.ActualHeight == 26);
            CheckActionGap(cards[1].CanvasRoot, cards[1].Actions);
            cards[0].RevealActions(true);
            cards[0].Actions.Copy = _ => Task.FromResult(true);
            cards[0].Actions.CopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            cards[0].CanvasRoot.InvalidateMeasure();
            RenderCards(Path.ChangeExtension(file, "copied-dark.png"));
            CheckActionGap(cards[0].CanvasRoot, cards[0].Actions);
            cards = [
                new Popup(new(-1, "信息", "登录验证", "验证码 012345https://accounts.example.com/login", 4), 8),
                new Popup(new(-2, "邮件", "确认新设备", "代码已发送。请使用验证码 003129，https://example.com/verify", 6), 8),
                new Popup(new(-3, "信息", "安全提醒", "https://example.com/login 验证码 005133", 4), 8)
            ];
            RenderCards(Path.ChangeExtension(file, "near-dark.png"));
            GlassTheme.SetAppearance(Appearance.Light);
            RenderCards(Path.ChangeExtension(file, "near.png"));
            Assert(cards[0].Actions.CopyLabel.Text == "012345" && cards[0].Actions.LinkLabel.Text == "accounts.example.com");
            Assert(cards[2].Actions.LinkLabel.Text == "example.com" && cards[2].Body.Value.StartsWith("https://"));
            foreach (var item in cards) CheckActionGap(item.CanvasRoot, item.Actions);
            cards = [
                new Popup(new(1, "微信", "林晓", "刚收到了。", 4, "com.tencent.xin"), 8),
                new Popup(new(4, "微信", "苏宁", "兑换码：WEEK-ENDS-0038", 4, "com.tencent.xin"), 8),
                new Popup(new(5, "微信", "开发讨论", "API 密钥：Demo_Only-Example002", 4, "com.tencent.xin"), 8)
            ];
            cards[0].SetNotice(new(2,"微信","林晓","发给你了。",4,"com.tencent.xin"),8);
            cards[0].SetNotice(new(3,"微信","林晓","012305",4,"com.tencent.xin"),8);
            RenderCards(Path.ChangeExtension(file, "chat.png"));
            cards[0].StackToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            RenderCards(Path.ChangeExtension(file, "chat-expanded.png"));
            GlassTheme.SetAppearance(Appearance.Dark);
            RenderCards(Path.ChangeExtension(file, "chat-expanded-dark.png"));
            cards[0].LessButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            RenderCards(Path.ChangeExtension(file, "chat-dark.png"));
            Assert(cards[2].Actions.CopyLabel.Text == "•••• e002" && !cards[2].Body.Value.Contains("Demo_Only"));
            GlassTheme.SetAppearance(Appearance.Dark);
            cards = samples.Select(n => new Popup(n, 8)).ToArray();
            RenderCards(Path.ChangeExtension(file,"dark.png"));
            CheckTextAlignment(file);
            Assert(((SolidColorBrush)cards[0].Body.Foreground).Color.R > 180);
            return 0;
        } catch (Exception e) {
            File.WriteAllText(file + ".error.txt", e.ToString());
            return 1;
        }
    }
}
