using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Inow;

internal sealed class HistoryRows : ListBox
{
    // Restore a batch in one selection change, even after a large "Select all".
    internal void RestoreSelection(System.Collections.Generic.IEnumerable<HistoryEntry> items) =>
        SetSelectedItems(items);
}

internal partial class HistoryWindow
{
    bool Batch => Rows.SelectionMode == SelectionMode.Multiple;
    string? beforeBatch;
    HistoryEntry[] pendingDelete = [];
    bool deleting;

    void BeginSelection(object sender, RoutedEventArgs e)
    {
        if (Batch || Rows.Items.Count == 0) return;
        beforeBatch = SelectedPath;
        Rows.SelectionMode = SelectionMode.Multiple;
        Rows.UnselectAll();
        if (Rows.Items.Cast<HistoryEntry>().Any(x => x.Group != null)) Filter();
        ListHeader.Visibility = DeleteCurrent.Visibility = Visibility.Collapsed;
        BatchBar.Visibility = Visibility.Visible;
        ShowSelection();
        Motion.FadeIn(BatchBar);
        SelectAllButton.Focus();
    }

    void ToggleAll(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItems.Count == Rows.Items.Count) Rows.UnselectAll();
        else Rows.SelectAll();
    }

    void CancelBatch(object sender, RoutedEventArgs e) => FinishBatch(0);

    void FinishBatch(int fallbackIndex)
    {
        rebuilding = true;
        Rows.UnselectAll();
        Rows.SelectionMode = SelectionMode.Single;
        var items = Rows.Items.Cast<HistoryEntry>();
        Rows.SelectedItem = items.FirstOrDefault(x => x.Path == beforeBatch)
            ?? items.ElementAtOrDefault(Math.Min(fallbackIndex, Rows.Items.Count - 1));
        beforeBatch = null;
        rebuilding = false;
        BatchBar.Visibility = Visibility.Collapsed;
        ListHeader.Visibility = DeleteCurrent.Visibility = Visibility.Visible;
        Filter(fallbackIndex);
        SelectMode.Focus();
    }

    void RowActionVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Motion.FadeIn((Button)sender, 95);
    }

    void DeleteRow(object sender, RoutedEventArgs e)
    {
        if (!Batch && sender is Button { DataContext: HistoryEntry entry }) RequestDelete([entry]);
    }

    void DeleteSelection(object sender, RoutedEventArgs e) =>
        RequestDelete(Rows.SelectedItems.Cast<HistoryEntry>().ToArray());

    void RequestDelete(HistoryEntry[] entries)
    {
        if (entries.Length == 0 || DeleteDialog.IsVisible || Sheet.IsVisible || StartupPrompt.IsVisible) return;
        // Freeze the exact records the user is confirming, independent of live updates.
        pendingDelete = entries;
        DeleteTitle.Text = $"删除这 {entries.Length:N0} 条通知？";
        DeleteHint.Text = "将永久删除本机记录和对应的原始文件。\n不会影响 iPhone 上的通知。";
        CancelDelete.Content = "取消";
        ConfirmDelete.Content = "删除";
        ConfirmDelete.Visibility = Visibility.Visible;
        Panes.IsHitTestVisible = false;
        DeleteDialog.Visibility = Visibility.Visible;
        Motion.FadeIn(DeleteDialog);
        CancelDelete.Focus();
    }

    void DismissDelete(object sender, RoutedEventArgs e)
    {
        if (deleting) return;
        pendingDelete = [];
        DeleteDialog.Visibility = Visibility.Collapsed;
        Panes.IsHitTestVisible = true;
        if (Batch) CancelSelection.Focus();
        else Rows.Focus();
    }

    async void ConfirmRemoval(object sender, RoutedEventArgs e)
    {
        if (deleting || pendingDelete.Length == 0) return;
        deleting = true;
        ConfirmDelete.IsEnabled = CancelDelete.IsEnabled = false;
        ConfirmDelete.Content = "删除中…";
        var entries = pendingDelete;
        pendingDelete = [];
        var (removed, summaryFailed) = await Task.Run(() => Capture.Delete(entries));
        if (closed) return;

        // Discard older disk reads that may still contain the removed rows.
        reload++;
        loading = false;
        int next = Math.Max(0, Rows.SelectedIndex);
        data.RemoveAll(x => removed.Contains(x.Path));
        changed.ExceptWith(removed);
        ApplyChanges(next);
        int failed = entries.Length - removed.Count;
        if (Batch && failed == 0) FinishBatch(next);
        deleting = false;
        ConfirmDelete.IsEnabled = CancelDelete.IsEnabled = true;
        if (failed == 0 && !summaryFailed) {
            DismissDelete(sender, e);
            if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
            return;
        }
        DeleteTitle.Text = failed > 0 ? $"有 {failed:N0} 条通知未删除" : "已删除通知，汇总文件未更新";
        DeleteHint.Text = (failed > 0 ? "请检查原始文件的访问权限或占用情况。" : "")
            + (summaryFailed ? "请关闭「历史通知.txt」后重新导出，旧汇总可能仍含已删除的内容。" : "");
        ConfirmDelete.Visibility = Visibility.Collapsed;
        CancelDelete.Content = "知道了";
        CancelDelete.Focus();
    }
}
