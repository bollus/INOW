using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Inow;

internal partial class HistoryWindow
{
    readonly SoftwareUpdates updates;
    bool updatesRequested;
    void SoftwareClick(object sender, RoutedEventArgs e) => OpenUpdates();
    internal void OpenUpdates()
    {
        if (StartupPrompt.IsVisible) { updatesRequested = true; return; }
        if (DeleteDialog.IsVisible || dismissing) return;
        bool entering = !Sheet.IsVisible;
        if (entering) OpenSettings();
        Options.Visibility = Commands.Visibility = Visibility.Collapsed;
        UpdatesPanel.Visibility = Visibility.Visible;
        if (!entering) Motion.Navigate(UpdatesPanel);
        UpdateBack.Focus();
        if (updates.Release == null) _ = updates.CheckAsync();
    }

    void UpdateBackClick(object sender, RoutedEventArgs e) => BackFromUpdates();
    void BackFromUpdates()
    {
        UpdatesPanel.Visibility = Visibility.Collapsed;
        Options.Visibility = Visibility.Visible;
        SoftwareButton.Focus();
        Motion.Navigate(Options, back:true);
    }

    void AutoCheckClick(object sender, RoutedEventArgs e)
    {
        preferences.AutoCheckUpdates = AutoCheckSwitch.IsChecked == true;
        updates.Schedule(preferences.AutoCheckUpdates);
        save?.Invoke(false);
    }

    void UpdateActionClick(object sender, RoutedEventArgs e)
    {
        if (updates.Busy) return;
        if (updates.CanInstall) {
            SaveTint();
            _ = updates.InstallAsync();
        } else _ = updates.CheckAsync();
    }

    internal Action<string> OpenBrowser { get; set; } = url =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    void RepositoryPageClick(object sender, RoutedEventArgs e) => OpenProjectPage(AppRelease.Repository);

    void ReleasePageClick(object sender, RoutedEventArgs e) =>
        OpenProjectPage(updates.Release?.Notes ?? AppRelease.Repository + "/releases/latest");

    void OpenProjectPage(string url)
    {
        try { OpenBrowser(url); }
        catch (System.ComponentModel.Win32Exception) {
            UpdateStatus.Text = $"无法打开浏览器，请手动访问 {url}";
            UpdateStatus.SetResourceReference(TextBlock.ForegroundProperty, "DangerInk");
        }
    }

    void RefreshUpdates()
    {
        var release = updates.Release;
        var state = updates.State;
        bool available = release != null;
        bool error = state == UpdateState.Failed;
        AutoCheckSwitch.IsChecked = preferences.AutoCheckUpdates;
        UpdateDot.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.ToolTip = available ? $"设置 · 可更新至 {release!.Version}" : "设置";
        VersionHint.Text = available ? $"有新版本 {release!.Version}" : SoftwareUpdates.Current.ToString();
        VersionHint.SetResourceReference(TextBlock.ForegroundProperty, available ? "Blue" : "Secondary");
        UpdateTitle.Text = $"INOW {release?.Version ?? SoftwareUpdates.Current}";
        UpdateVersion.Text = available ? $"当前版本 {SoftwareUpdates.Current}  ·  {release!.Size / 1048576d:F1} MB" : "Windows x64  ·  正式版";
        UpdateStatus.Text = state switch {
            UpdateState.Checking => "正在检查更新…",
            UpdateState.Available => "有新版本可用。更新后将自动重启，设置和通知记录会保留。",
            UpdateState.Downloading => updates.Percent == 100 ? "正在校验更新包…" : $"正在下载更新  {updates.Percent}%",
            UpdateState.Restarting => "正在启动新版 INOW…",
            UpdateState.Current => "已是最新版本。",
            UpdateState.Failed => updates.Error,
            _ => "从 GitHub 检查新版本。"
        };
        UpdateStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerInk" : "Secondary");
        DownloadTrack.Visibility = state == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        DownloadScale.ScaleX = updates.Percent / 100d;
        UpdateAction.IsEnabled = !updates.Busy;
        UpdateAction.Content = state switch {
            UpdateState.Downloading => "正在下载",
            UpdateState.Restarting => "正在重启",
            UpdateState.Checking => "检查中…",
            _ when available => "更新并重启",
            _ when error => "重新检查",
            _ => "检查更新"
        };
        UpdateAction.SetResourceReference(Control.BackgroundProperty, available ? "Action" : "PopupButton");
        if (available) UpdateAction.Foreground = Brushes.White;
        else UpdateAction.SetResourceReference(Control.ForegroundProperty, "Blue");
    }
}
