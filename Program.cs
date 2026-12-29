using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace Inow;

internal static class AppData
{
    internal static readonly string Folder = Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    // Use one profile for settings, icons, logs and notifications. Keep existing
    // installations in place to avoid copying or splitting private records.
    internal static string Resolve(string root)
    {
        string current = Path.Combine(root, "INOW");
        string previous = Path.Combine(root, "INPOW");
        if (Directory.Exists(current)) return current;
        return File.Exists(Path.Combine(previous, "settings.json")) || Directory.Exists(Path.Combine(previous, "Samples"))
            ? previous : current;
    }
}

internal sealed class Settings
{
    public string Phone { get; set; } = "";
    public int Seconds { get; set; } = 8;
    public FoldMode Fold { get; set; } = FoldMode.Sender;
    public int FoldMinutes { get; set; } = 5;
    public int RecentHours { get; set; }
    public WeChatMode WeChat { get; set; } = WeChatMode.Sender;
    public bool AutoSave { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    // Older configuration files omit this flag. Upgrades must not prompt again.
    public bool StartupPromptPending { get; set; }
    public int GlassTint { get; set; } = GlassTheme.DefaultTint;
    public Appearance Appearance { get; set; }
    public int Corner { get; set; }
    static readonly string FilePath = Path.Combine(AppData.Folder, "settings.json");
    public static Settings Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new() { StartupPromptPending = true };
        try {
            var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new();
            if (!Enum.IsDefined(loaded.Fold)) loaded.Fold = FoldMode.Sender;
            if (loaded.FoldMinutes is not (1 or 5 or 15 or 30)) loaded.FoldMinutes = 5;
            if (loaded.RecentHours is not (0 or 1 or 24 or 168 or 720)) loaded.RecentHours = 0;
            return loaded;
        }
        catch { return new(); }
    }
    public void Save(string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this));
    }
}

internal sealed class Program
{
    static readonly Notice[] Samples = [
        new(-1, "微信", "林晓 👩🏻‍💻", "", 4, "com.tencent.xin"),
        new(-2, "日历", "产品设计评审", "10 分钟后开始 · 3 楼会议室", 5),
        new(-3, "邮件", "陈嘉宁", "周五的会议纪要已发出，附件里有更新后的项目时间表。👌", 6)
    ];
    readonly StackHost host = new();
    readonly Settings settings;
    readonly SoftwareUpdates updates;
    readonly bool testing;
    Program(bool testing = false)
    {
        this.testing = testing;
        settings = testing ? new Settings() : Settings.Load();
        updates = new(() => history is { IsVisible:true, WindowState: not WindowState.Minimized },
            () => Application.Current.Shutdown());
    }
    readonly Forms.NotifyIcon tray = new();
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    string statusText = "";
    int? battery;
    TrayMenu? quick;
    HistoryWindow? history;
    bool online;
    DateTime lastWriteError;
    CancellationTokenSource? source;
    readonly SemaphoreSlim connectionSlot = new(1, 1);
    bool paused, locked, exiting, checkLink;

    [STAThread]
    static int Main(string[] args)
    {
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
        Forms.Application.EnableVisualStyles();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        GlassTheme.SetAppearance(Appearance.Light);
        if (args is ["--updated", ..]) {
            if (!UpdateHandoff.Accept(args)) return 1;
            args = args.Length == 4 ? [LoginStartup.Argument] : [];
        }
        if (args.Length == 2 && args[0] == "--check") return Checks.Run(args[1], Samples);
        if (args.Length == 2 && args[0] == "--check-history") {
            app.Startup += async (_,_) => {
                try {
                    await Checks.History(args[1]);
                    app.Shutdown(0);
                } catch (Exception ex) {
                    File.WriteAllText(args[1] + ".error.txt", ex.ToString());
                    app.Shutdown(1);
                }
            };
            return app.Run();
        }
        if (args.Length == 2 && args[0] == "--smoke") {
            var test = new Program(true);
            app.Startup += async (_, _) => {
                try {
                    test.Start();
                    await Checks.Tray(test.Actions(true), args[1]);
                    await Checks.Windows(test.host, args[1]);
                    app.Shutdown(0);
                } catch (Exception e) {
                    File.WriteAllText(args[1], e.ToString());
                    app.Shutdown(1);
                }
            };
            app.Exit += (_, _) => test.Stop();
            return app.Run();
        }
        // Share the instance gate with legacy builds that use the same profile.
        using var open = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\INPOW.Open");
        using var mutex = new Mutex(true, "Local\\INPOW.Tray", out bool first);
        bool atLogin = Array.IndexOf(args, LoginStartup.Argument) >= 0;
        if (!first) {
            if (!atLogin && Array.IndexOf(args, "--tray") < 0) open.Set();
            return 0;
        }
        Diagnostics.Enabled = true;
        Diagnostics.Log("start");
        new LoginStartup().UpgradeExisting();
        if (Array.IndexOf(args, "--history") >= 0) Capture.Start(history: true);
        var program = new Program { checkLink = Array.IndexOf(args, "--diagnose") >= 0 };
        var listener = ThreadPool.RegisterWaitForSingleObject(open, (_, _) =>
            program.ui.InvokeAsync(program.OpenHistory), null, Timeout.Infinite, false);
        app.Startup += (_, _) => {
            program.Start(atLogin, openingHistory: args.Length == 0);
            if (args.Length == 0) program.OpenHistory();
        };
        app.Exit += (_, _) => { listener.Unregister(null); program.Stop(); };
        return app.Run();
    }

    static Icon TrayIcon()
    {
        using var stream = Application.GetResourceStream(new Uri("INOW.ico", UriKind.Relative)).Stream;
        return new Icon(stream, 48, 48);
    }

    void Start(bool atLogin = false, bool openingHistory = false)
    {
        GlassTheme.SetAppearance(settings.Appearance);
        GlassTheme.Apply(settings.GlassTint);
        SetAuto(settings.AutoSave, false);
        Diagnostics.Log(Capture.AutoSave ? "automatic history enabled" : "automatic history disabled");
        Capture.WriteFailed += WriteError;
        tray.Icon = TrayIcon();
        tray.MouseClick += (_, args) => {
            if (args.Button == Forms.MouseButtons.Left) OpenHistory();
            if (args.Button == Forms.MouseButtons.Right) ShowTrayMenu();
        };
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
        SystemParameters.StaticPropertyChanged += WorkAreaChanged;
        tray.Visible = true;
        if (!testing) {
            updates.Discovered += version => {
                if (!locked && !exiting && settings.AutoCheckUpdates)
                    tray.ShowBalloonTip(5000, $"INOW {version} 可用", "点击查看更新，下载后将自动重启 INOW。", Forms.ToolTipIcon.Info);
            };
            tray.BalloonTipClicked += (_,_) => ViewUpdates();
            updates.Schedule(settings.AutoCheckUpdates);
        }
        Apply();
        Restart(announce: !atLogin);
        if (!atLogin && settings.Phone == "" && !(openingHistory && settings.StartupPromptPending)) Guide();
    }

    void PreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        ui.InvokeAsync(() => {
            if (!exiting && settings.Appearance == Appearance.System) GlassTheme.SetAppearance(settings.Appearance);
        });
    }

    void SessionChanged(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            ui.InvokeAsync(() => { locked = args.Reason == SessionSwitchReason.SessionLock; Restart(); });
    }

    void WorkAreaChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.WorkArea)) ui.InvokeAsync(host.Layout);
    }

    static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    void OpenHistory()
    {
        if (exiting) return;
        if (history == null) {
            history = new HistoryWindow(enabled => SetAuto(enabled), () => Actions(false),
                settings, privacyChanged => { Save(); if (privacyChanged) Restart(); }, Demo, updates: updates);
            history.Closed += (_,_) => history = null;
            history.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(tray.Icon!.Handle,
                Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            history.SetStatus(statusText, online, battery);
            history.Show();
            if (settings.StartupPromptPending) {
                host.Remove(-10);
                history.OfferStartup(() => { if (settings.Phone == "") Guide(); });
            }
        }
        if (history.WindowState == WindowState.Minimized) history.WindowState = WindowState.Normal;
        history.Activate();
    }

    void SetAuto(bool enabled, bool persist = true)
    {
        settings.AutoSave = Capture.AutoSave = enabled;
        history?.SetAuto();
        if (persist) Save();
    }

    void WriteError()
    {
        if ((DateTime.UtcNow - lastWriteError).TotalMinutes < 1) return;
        lastWriteError = DateTime.UtcNow;
        host.Push(new(-15, "INOW", "通知保存失败", "请检查磁盘空间和通知目录权限。"));
    }

    void Guide() => host.Push(new(-10, "INOW", "已在托盘运行",
        "右键点击任务栏的蓝色气泡，选择已配对的 iPhone。左键打开通知中心。"));

    void Demo()
    {
        host.Remove(-10);
        foreach (var sample in Samples) {
            var n = sample.Id != -1 ? sample : settings.WeChat switch {
                WeChatMode.Sender => sample,
                WeChatMode.Full => sample with { Message = "到楼下了，给你带了杯拿铁 ☕" },
                _ => sample with { Title = Protocol.PrivateTitle }
            };
            host.Push(n with { Source = n.Source + " · 演示" });
        }
    }

    void Apply()
    {
        host.Seconds = settings.Seconds;
        host.Fold = settings.Fold;
        host.FoldMinutes = settings.FoldMinutes;
        host.Bottom = settings.Corner % 2 == 1;
        host.LeftSide = settings.Corner >= 2;
        host.Layout();
    }

    void Save()
    {
        Apply();
        history?.SyncSettings();
        try { settings.Save(); }
        catch { host.Push(new(-11, "INOW", "无法保存偏好", "本次运行中仍然有效。")); }
    }

    internal MenuAction[] Actions(bool all)
    {
        var items = new System.Collections.Generic.List<MenuAction>();
        if (all) {
            items.Add(new("打开通知中心", "\uEA8F", OpenHistory));
            items.Add(new("设置", "\uE713", () => { OpenHistory(); history?.OpenSettings(); }));
            items.Add(new(updates.Release is { } r ? $"软件更新 · {r.Version}" : "检查更新", "\uE895", ViewUpdates));
        }
        items.Add(new("选择已配对的 iPhone", "\uE8EA", Load: PhoneChoices, Separate: all));
        items.Add(new("蓝牙与连接", "\uE702", Children: [
            new("修复通知订阅并检测", "\uE72C", () => { checkLink = true; Restart(); }),
            new("查看连接日志", "\uE9D5", () => {
                if (File.Exists(Diagnostics.FilePath)) Process.Start(new ProcessStartInfo(Diagnostics.FilePath) { UseShellExecute = true });
            }),
            new("打开 Windows 蓝牙设置", "\uE713", () =>
                Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true })),
            new("断开并忘记选择", "\uE711", () => { settings.Phone = ""; Save(); Restart(); Guide(); }, Destructive:true, Separate:true)
        ]));
        if (all) {
            items.Add(new("预览三条悬浮通知", "\uE7F4", Demo, Separate:true));
            MenuAction Privacy(string name, WeChatMode mode) => new(name, "", () => {
                if (settings.WeChat != mode) { settings.WeChat = mode; Save(); Restart(); }
            }, Checked:settings.WeChat == mode);
            items.Add(new("微信通知", "\uE8BD", Children:[
                Privacy("只显示发送者",WeChatMode.Sender), Privacy("只提示有新消息",WeChatMode.Hidden),
                Privacy("显示发送者和内容",WeChatMode.Full)
            ]));
            MenuAction Corner(string name, int i) => new(name, "", () => { settings.Corner = i; Save(); }, Checked:settings.Corner == i);
            items.Add(new("悬浮位置", "\uE740", Children:[
                Corner("左上角",2), Corner("右上角",0), Corner("左下角",3), Corner("右下角",1)
            ]));
            MenuAction Duration(int s) => new(s == 0 ? "不自动消失" : s + " 秒", "", () => {
                settings.Seconds = s; Save();
            }, Checked:settings.Seconds == s);
            items.Add(new("新通知停留时间", "\uE916", Children:[
                Duration(5), Duration(8), Duration(15), Duration(30), Duration(0)
            ]));
            items.Add(new("自动保存所有通知", "\uE896", () => SetAuto(!settings.AutoSave), Checked:settings.AutoSave));
        }
        items.Add(new("文件与导出", "\uE8B7", Children:[
            new("汇总并打开历史文本", "\uE8A5", () => {
                try {
                    if (Capture.RefreshSummary() > 0)
                        Process.Start(new ProcessStartInfo(Capture.Summary) { UseShellExecute = true });
                    else host.Push(new(-14, "INOW", "还没有保存的通知", "右键托盘，选择「补存手机现有通知」。"));
                } catch (Exception) { host.Push(new(-14, "INOW", "无法打开历史通知", "请查看原始通知文件夹。")); }
            }),
            new("导出一条现有通知（优先微信）", "\uEDE1", () => Import(false)),
            new("打开原始通知文件夹", "\uE8B7", () => OpenFolder(Capture.Folder), Separate:true),
            new("打开本地图标文件夹", "\uEB9F", () => {
                Directory.CreateDirectory(Path.Combine(LocalIcons.Folder, "WeChat"));
                OpenFolder(LocalIcons.Folder);
            })
        ], Separate:true));
        items.Add(new("补存手机现有通知", "\uE74E", () => Import(true)));
        items.Add(new("清空悬浮通知", "\uE894", host.Clear, Separate:true));
        items.Add(new(paused ? "恢复接收" : "暂停接收", paused ? "\uE768" : "\uE769",
            () => { paused = !paused; Restart(); }));
        items.Add(new("退出 INOW", "\uE7E8", () => Application.Current.Shutdown(), Destructive:true, Separate:true));
        return items.ToArray();
    }

    void Import(bool history)
    {
        if (settings.Phone == "" || paused || locked) {
            host.Push(new(-14, "INOW", "请先连接手机并恢复接收", ""));
            return;
        }
        Capture.Start(history:history);
        Restart();
    }

    async Task<MenuAction[]> PhoneChoices()
    {
        try {
            var devices = await Ancs.Paired();
            if (devices.Length == 0) return [new("请先配对 iPhone", "\uE8EA")];
            return Array.ConvertAll(devices, device => new MenuAction(device.Name, "\uE8EA", () => {
                if (exiting) return;
                settings.Phone = device.Id; Save(); Restart();
            }, Checked:settings.Phone == device.Id));
        } catch { return [new("请检查蓝牙是否已打开", "\uE702")]; }
    }

    void ViewUpdates()
    {
        OpenHistory();
        history?.OpenUpdates();
    }

    void ShowTrayMenu()
    {
        quick?.Close();
        quick = new TrayMenu(Actions(true), TrayStatus);
        quick.Closed += (_,_) => quick = null;
        quick.OpenAtCursor();
    }

    string TrayStatus => battery is int value ? $"iPhone 已连接 · {value}%" : statusText;

    void Status(string message, bool connected = false)
    {
        online = connected;
        if (!online) battery = null;
        statusText = message;
        RefreshStatus();
    }

    void RefreshStatus()
    {
        history?.SetStatus(statusText, online, battery);
        quick?.UpdateStatus(TrayStatus);
        var text = battery is int value ? $"iPhone {value}% · {statusText}" : statusText;
        tray.Text = "INOW · " + text[..Math.Min(50, text.Length)];
    }

    void Restart(bool announce = true)
    {
        if (exiting) return;
        source?.Cancel();
        host.ClearImmediately();
        if (locked || paused) { Status("已暂停"); return; }
        if (settings.Phone == "") { Status("尚未选择设备"); return; }
        source = new();
        _ = Connect(settings.Phone, source, announce);
    }

    async Task Connect(string id, CancellationTokenSource current, bool announce)
    {
        var token = current.Token;
        bool firstAttempt = announce;
        int failures = 0;
        try {
            while (!token.IsCancellationRequested) {
                Status("正在连接 iPhone…");
                // A manual restart may cancel a session in the middle of a WinRT call.
                // Let its GATT handles close before opening another session.
                await connectionSlot.WaitAsync(token);
                try {
                    token.ThrowIfCancellationRequested();
                    var probe = checkLink;
                    checkLink = false;
                    await new Ancs(host, message => {
                        if (token.IsCancellationRequested) return;
                        failures = 0;
                        host.Remove(-12);
                        Status(message, true);
                        if (firstAttempt && !message.StartsWith("已收到通知")) host.Push(new(-13, "INOW", "已订阅 iPhone 通知", "等待手机推送新通知。右键托盘图标可查看接收状态。"));
                        firstAttempt = false;
                    }, probe, settings.WeChat, value => {
                        if (token.IsCancellationRequested || !online || battery == value) return;
                        battery = value;
                        RefreshStatus();
                    }).Listen(id, token);
                } catch (Exception e) {
                    if (token.IsCancellationRequested) return;
                    Diagnostics.Log($"session end {e.GetType().Name} 0x{e.HResult:X8} method={e.TargetSite?.Name}");
                    string reason = e switch {
                        OperationCanceledException => "iPhone 已断开，将自动重连",
                        UnauthorizedAccessException => "蓝牙访问受限，将自动重试",
                        IOException => e.Message,
                        _ => "连接中断，将自动重试"
                    };
                    Status(reason);
                    if (firstAttempt) host.Push(new(-12, "INOW", reason,
                        "手机回到蓝牙范围后，INOW 会自动恢复通知订阅。"));
                    firstAttempt = false;
                } finally {
                    connectionSlot.Release();
                }
                if (token.IsCancellationRequested) return;
                host.Remove(-13);
                host.ClearPhone();
                await Task.Delay(failures++ switch { 0 => 2000, 1 => 5000, _ => 12000 }, token);
            }
        } catch (OperationCanceledException) { }
        finally {
            if (source == current) source = null;
            current.Dispose();
        }
    }

    void Stop()
    {
        updates.Stop();
        Capture.WriteFailed -= WriteError;
        Diagnostics.Log("stop");
        exiting = true;
        SystemEvents.SessionSwitch -= SessionChanged;
        SystemEvents.UserPreferenceChanged -= PreferenceChanged;
        SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
        source?.Cancel();
        tray.Visible = false;
        tray.Icon?.Dispose();
        tray.Dispose();
        quick?.Close();
    }
}
