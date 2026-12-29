using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Inow;

internal enum FoldMode { Off, Sender, Application }

internal static class NotificationGroups
{
    // Titles are a best-effort conversation identifier. Never group anonymous senders together.
    internal static (string App, string Sender)? Key(FoldMode mode, string bundle, string title, byte category)
    {
        if (mode == FoldMode.Off || string.IsNullOrWhiteSpace(bundle)) return null;
        string app = bundle.ToLowerInvariant();
        if (mode == FoldMode.Application) return (app, "");
        if (category is not (4 or 6) && !Protocol.IsWeChat(bundle) &&
            app is not ("com.apple.mobilesms" or "ph.telegra.telegraph" or "com.tencent.mqq")) return null;
        string sender = title.Trim();
        if (sender.Length is 0 or > 80 || sender.Contains("条新消息") || sender.Contains('\uFFFD') ||
            sender is "新消息" or "新通知" or "通知" or "微信" or "微信通知" or "收到新通知" or "信息" or "邮件" ||
            sender.Equals("WeChat", StringComparison.OrdinalIgnoreCase) ||
            sender.Equals("Telegram", StringComparison.OrdinalIgnoreCase)) return null;
        return (app, sender);
    }

    // Start with the oldest event. The group has a maximum span, not a sliding inactivity timeout.
    internal static List<List<HistoryEntry>> Build(List<HistoryEntry> items, FoldMode mode, int minutes)
    {
        var active = new Dictionary<(string,string),List<HistoryEntry>>();
        var groups = new List<List<HistoryEntry>>();
        for (int i = items.Count - 1; i >= 0; i--) {
            var item = items[i];
            var key = Key(mode, item.Bundle, item.Title, item.Category);
            if (key != null && active.TryGetValue(key.Value, out var group) &&
                item.Time - group[0].Time <= TimeSpan.FromMinutes(minutes)) group.Add(item);
            else {
                groups.Add([item]);
                if (key != null) active[key.Value] = groups[^1];
            }
        }
        foreach (var group in groups) group.Reverse();
        return groups.OrderByDescending(g => g[0].Time).ThenByDescending(g => g[0].Path).ToList();
    }
}

internal partial class HistoryWindow
{
    readonly Dictionary<string, StackMotion> unfolded = new();
    readonly DispatcherTimer expiry = new() { Interval = TimeSpan.FromSeconds(20) };
    List<HistoryEntry> recent = new();
    DateTime Cutoff => preferences.RecentHours == 0 ? DateTime.MinValue : DateTime.Now.AddHours(-preferences.RecentHours);

    List<HistoryEntry> FoldRows(List<HistoryEntry> matches, ref string? current)
    {
        foreach (var item in matches) { item.Group = null; item.Reveal = null; }
        if (Batch || preferences.Fold == FoldMode.Off || Query.Text.Trim().Length > 0) return matches;
        var rows = new List<HistoryEntry>();
        foreach (var group in NotificationGroups.Build(matches, preferences.Fold, preferences.FoldMinutes)) {
            var head = group[0];
            rows.Add(head);
            if (group.Count == 1) continue;
            string anchor = group[^1].Path;
            bool expanded = unfolded.TryGetValue(anchor, out var motion);
            head.Group = new(anchor, group, expanded, motion ?? new());
            if (expanded) {
                foreach (var member in group.Skip(1)) { member.Reveal = motion; rows.Add(member); }
            }
            else foreach (var child in group)
                if (child.Path == current) { current = head.Path; break; }
        }
        return rows;
    }

    int activeSlides;
    Panel? slidePanel;
    readonly List<StackRow> slidingRows = new();
    void SlideRows(object? sender, EventArgs e)
    {
        if (slidePanel == null) return;
        slidingRows.Clear();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(slidePanel); i++) {
            if (VisualTreeHelper.GetChild(slidePanel,i) is ListBoxItem { DataContext: HistoryEntry } row &&
                VisualTreeHelper.GetChildrenCount(row) > 0 && VisualTreeHelper.GetChild(row,0) is StackRow slot)
                slidingRows.Add(slot);
        }
        // Recycled containers need not be in visual order.
        slidingRows.Sort(static (a,b) => VisualTreeHelper.GetOffset((Visual)a.TemplatedParent).Y.CompareTo(
            VisualTreeHelper.GetOffset((Visual)b.TemplatedParent).Y));
        double y = 0;
        foreach (var slot in slidingRows) {
            slot.Offset(y);
            y += slot.Child.DesiredSize.Height - slot.RenderSize.Height;
        }
    }

    void ToggleGroup(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Name: "FoldButton" or "EdgeButton" or "LessButton",
            DataContext: HistoryEntry { Group: { } info } entry } || Batch ||
            Rows.ItemsSource is not ObservableCollection<HistoryEntry> rows) return;
        e.Handled = true;
        if (info.Motion.Moving) return;
        // Preserve the realised rows, selection and glass layers outside this group.
        int index = rows.IndexOf(entry);
        if (index < 0) return;
        // The default recycling cache extends one viewport past the visible rows.
        // Keep normal virtualised sizing for stacks taller than that cache.
        if (Rows.IsVisible && SystemParameters.ClientAreaAnimation && info.Count * 104 <= Rows.ActualHeight &&
            Rows.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem container &&
            VisualTreeHelper.GetParent(container) is Panel panel) {
            info.Motion.ReserveRows = true;
            slidePanel = panel;
            if (++activeSlides == 1) Rows.LayoutUpdated += SlideRows;
        }
        void EndSlide()
        {
            if (!info.Motion.ReserveRows) return;
            info.Motion.ReserveRows = false;
            if (--activeSlides != 0) return;
            Rows.LayoutUpdated -= SlideRows;
            foreach (var slot in slidingRows) slot.Offset(0);
            slidingRows.Clear();
            slidePanel = null;
        }
        if (!info.Expanded) {
            Rows.SelectedItem = entry;
            unfolded[info.Anchor] = info.Motion;
            entry.SetExpanded(true);
            for (int i = 1; i < info.Count; ++i) {
                info.Items[i].Reveal = info.Motion;
                rows.Insert(index + i, info.Items[i]);
            }
            info.Motion.Move(true, Rows.IsVisible, EndSlide);
        } else {
            info.Motion.Move(false, Rows.IsVisible, () => {
                EndSlide();
                if (closed || unfolded.GetValueOrDefault(info.Anchor) != info.Motion) return;
                unfolded.Remove(info.Anchor);
                // A notification or filter change may have replaced the group mid-flight.
                if (Rows.ItemsSource != rows || entry.Group != info) { Filter(); return; }
                int first = rows.IndexOf(entry);
                if (Rows.SelectedItem is HistoryEntry selected && info.Items.Contains(selected))
                    Rows.SelectedItem = entry;
                for (int i = info.Count - 1; i >= 1; --i) rows.RemoveAt(first + i);
                entry.SetExpanded(false);
            });
        }
    }
}
