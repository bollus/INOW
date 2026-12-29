using System;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Inow;

// The per-user Run entry is the source of truth. Never enable an absent entry
// or override the Task Manager's disabled state during an upgrade.
internal sealed class LoginStartup
{
    internal const string Argument = "--startup";
    const string Name = "INOW";
    readonly string runKey, approvalKey, command, previousCommand;
    internal LoginStartup() : this(@"Software\Microsoft\Windows\CurrentVersion", Environment.ProcessPath!) { }

    internal LoginStartup(string root, string executable)
    {
        runKey = root + @"\Run";
        approvalKey = root + @"\Explorer\StartupApproved\Run";
        command = $"\"{executable}\" {Argument}";
        var previousExe = Path.Combine(Path.GetDirectoryName(executable)!, "INPOW.exe");
        previousCommand = $"\"{previousExe}\" {Argument}";
    }

    static bool Disabled(RegistryKey? key, string name) =>
        key?.GetValue(name) is byte[] { Length: > 0 } bytes && bytes[0] is 3 or 7;

    internal void UpgradeExisting()
    {
        const string previous = "INPOW";
        try {
            using var run = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (run == null || run.GetValue(Name) != null || command.Length > 260) return;
            if (!string.Equals(run.GetValue(previous) as string, previousCommand, StringComparison.OrdinalIgnoreCase)) return;
            using var approved = Registry.CurrentUser.OpenSubKey(approvalKey);
            if (Disabled(approved, previous) || Disabled(approved, Name)) return;
            run.SetValue(Name, command, RegistryValueKind.String);
            try { run.DeleteValue(previous, throwOnMissingValue: false); }
            catch {
                run.DeleteValue(Name, throwOnMissingValue: false);
                throw;
            }
        } catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException) {
            Diagnostics.Log("startup migration unavailable");
        }
    }

    internal readonly record struct State(bool Registered, string Hint, bool Available = true, bool BlockedByWindows = false);

    internal State Read()
    {
        try {
            using var run = Registry.CurrentUser.OpenSubKey(runKey);
            var value = run?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return new(false, "登录 Windows 后在托盘运行");
            if (!string.Equals(value as string, command, StringComparison.OrdinalIgnoreCase)) {
                if (value is string old && old.EndsWith("\\INOW.exe\" " + Argument, StringComparison.OrdinalIgnoreCase))
                    return new(false, "启动路径已变更，开启后更新");
                return new(false, "已有同名启动项，请先在 Windows 中检查", false);
            }
            // Best-effort indication only. Windows owns the Task Manager override.
            using var approved = Registry.CurrentUser.OpenSubKey(approvalKey);
            if (Disabled(approved, Name))
                return new(true, "Windows 已禁用，请在任务管理器的启动应用中启用", BlockedByWindows: true);
            return new(true, "登录 Windows 后在托盘运行");
        } catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException) {
            return new(false, "无法读取 Windows 启动项", false);
        }
    }

    internal State Set(bool enabled)
    {
        var current = Read();
        if (!current.Available || current.Registered == enabled) return current;
        if (enabled && command.Length > 260) return current with { Hint = "路径过长，请将程序放到较短的路径" };
        try {
            using var run = Registry.CurrentUser.CreateSubKey(runKey);
            if (enabled) run.SetValue(Name, command, RegistryValueKind.String);
            else run.DeleteValue(Name, throwOnMissingValue: false);
        } catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException) {
            return current with { Hint = "无法更改启动项，请检查 Windows 权限" };
        }
        var actual = Read();
        return actual.Registered == enabled ? actual : actual with { Hint = "启动项未保存，请检查 Windows 设置" };
    }
}
