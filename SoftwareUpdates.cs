using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Inow;

internal enum UpdateState { Idle, Checking, Current, Available, Downloading, Restarting, Failed }

internal sealed class SoftwareUpdates
{
    internal static readonly Version Current = new(typeof(Program).Assembly.GetName().Version!.ToString(3));
    readonly UpdateFeed feed;
    readonly DispatcherTimer timer = new();
    readonly CancellationTokenSource lifetime = new();
    readonly Func<bool> showWindow;
    readonly Action shutdown;
    internal event Action? Changed;
    internal event Action<Version>? Discovered;
    internal UpdateState State { get; private set; }
    internal AppRelease? Release { get; private set; }
    internal int Percent { get; private set; }
    internal string Error { get; private set; } = "";
    internal bool Busy => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Restarting;
    internal bool CanInstall => Release != null && !Busy;
    internal SoftwareUpdates(Func<bool> showWindow, Action shutdown, UpdateFeed? feed = null)
    {
        this.showWindow = showWindow;
        this.shutdown = shutdown;
        this.feed = feed ?? new();
        timer.Tick += async (_,_) => {
            timer.Interval = TimeSpan.FromHours(12);
            await CheckAsync(true);
        };
    }

    internal void Schedule(bool enabled)
    {
        if (!enabled) { timer.Stop(); return; }
        if (timer.IsEnabled) return;
        timer.Interval = TimeSpan.FromSeconds(12);
        timer.Start();
    }

    internal void Stop() { timer.Stop(); lifetime.Cancel(); }

    void Set(UpdateState state)
    {
        State = state;
        Changed?.Invoke();
    }

    internal async Task CheckAsync(bool background = false)
    {
        if (Busy || lifetime.IsCancellationRequested) return;
        var previous = Release?.Version;
        Set(UpdateState.Checking);
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            Release = await feed.LatestAsync(Current, timeout.Token);
            Set(Release == null ? UpdateState.Current : UpdateState.Available);
            if (background && timer.IsEnabled && Release != null && previous != Release.Version)
                Discovered?.Invoke(Release.Version);
        } catch (Exception e) {
            Error = e is HttpRequestException or OperationCanceledException
                ? "暂时无法连接 GitHub，请稍后重试。" : "无法确认版本信息，请查看发布页。";
            Set(UpdateState.Failed);
        }
    }

    internal async Task InstallAsync()
    {
        if (Release is not { } release || Busy || lifetime.IsCancellationRequested) return;
        Percent = 0;
        Set(UpdateState.Downloading);
        string id = Guid.NewGuid().ToString("N");
        string target = Environment.ProcessPath!;
        string staged = target + "." + id + ".tmp";
        try {
            if (!Path.GetFileName(target).Equals("INOW.exe",StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.ChangeExtension(target,".dll"))) {
                Error = "请使用发布页提供的独立版更新。";
                Set(UpdateState.Failed);
                return;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var progress = new Progress<int>(p => {
                if (State == UpdateState.Downloading) { Percent = p; Changed?.Invoke(); }
            });
            await feed.StageAsync(release, staged, progress, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            Set(UpdateState.Restarting);
            await UpdateHandoff.ReplaceAsync(target, staged, id, showWindow());
            shutdown();
        } catch (Exception e) {
            Error = e switch {
                UnauthorizedAccessException => "目录不可写，请移到个人文件夹后重试。",
                HttpRequestException or OperationCanceledException => "下载中断，请检查网络后重试。",
                InvalidDataException or InvalidOperationException => "更新包校验失败，请重新下载。",
                _ => "无法完成更新，请重试或从发布页下载。"
            };
            Set(UpdateState.Failed);
        } finally { UpdateHandoff.Remove(staged); }
    }
}

internal static class UpdateHandoff
{
    static string EventName(string id) => @"Local\INOW.Update." + id;
    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Replace only our own single-file executable. The old process keeps serving
    // notifications until the new WPF process has loaded and signalled readiness.
    internal static async Task ReplaceAsync(string target, string staged, string id, bool showWindow)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(id), out bool created);
        if (!created) throw new IOException();
        string backup = target + "." + id + ".bak";
        File.Replace(staged, target, backup);
        try {
            var launch = new ProcessStartInfo(target) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)!,
                ArgumentList = { "--updated", Environment.ProcessId.ToString(), id }
            };
            if (!showWindow) launch.ArgumentList.Add("--tray");
            using var next = Process.Start(launch) ?? throw new IOException();
            bool ok = await Task.Run(() => {
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromSeconds(25) && !next.HasExited)
                    if (ready.WaitOne(100)) return true;
                return false;
            });
            if (!ok) throw new IOException();
        } catch {
            // The backup is the currently mapped Windows image. It can be
            // renamed, but cannot be opened as the source of ReplaceFile.
            File.Move(backup, target, overwrite:true);
            throw;
        }
    }

    internal static bool Accept(string[] args)
    {
        if (args.Length is not (3 or 4) || !int.TryParse(args[1],out int pid) ||
            !Guid.TryParseExact(args[2],"N",out var nonce)) return false;
        string id = nonce.ToString("N");
        try {
            using var prior = Process.GetProcessById(pid);
            using var ready = EventWaitHandle.OpenExisting(EventName(id));
            ready.Set();
            if (!prior.WaitForExit(30000)) return false;
            Remove(Environment.ProcessPath + "." + id + ".bak");
            return true;
        } catch (Exception e) when (e is ArgumentException or WaitHandleCannotBeOpenedException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}
