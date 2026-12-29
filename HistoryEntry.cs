using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Inow;

internal static class AppNames
{
    internal static readonly IReadOnlyDictionary<string,string> Known = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
        ["com.tencent.xin"] = "微信", ["com.apple.MobileSMS"] = "信息",
        ["com.apple.mobilemail"] = "邮件", ["com.apple.mobilephone"] = "电话",
        ["com.apple.mobilecal"] = "日历", ["com.apple.reminders"] = "提醒事项",
        ["com.tencent.mqq"] = "QQ", ["ph.telegra.telegraph"] = "Telegram",
        ["com.xiaomi.mihome"] = "米家"
    };

    internal static string Fallback(string bundle)
    {
        if (Known.TryGetValue(bundle, out var name)) return name;
        string suffix = bundle[(bundle.LastIndexOf('.') + 1)..];
        return suffix.Length == 0 ? "iPhone" : suffix;
    }
}

internal sealed record FoldInfo(string Anchor, IReadOnlyList<HistoryEntry> Items, bool Expanded, StackMotion Motion)
{
    public int Count => Items.Count;
    public string Hint => Expanded ? "收起这组通知" : $"展开这 {Count} 条通知";
}

// WPF tracks selected rows by identity. Resolving a lazy icon must never change a row's hash.
internal sealed class HistoryEntry(string path, DateTime time, string bundle, string app, string title,
    string subtitle, string message, bool imported, bool updated, byte category) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public FoldInfo? Group { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void SetExpanded(bool expanded)
    {
        Group = Group! with { Expanded = expanded };
        PropertyChanged?.Invoke(this, new(nameof(Group)));
        PropertyChanged?.Invoke(this, new(nameof(AppCaption)));
    }
    public StackMotion? Reveal { get; set; }
    public string AppCaption => Group is { Expanded:false } group ? $"{App} · {group.Count} 条通知" : App;
    public DateTime Time { get; } = time;
    public string Bundle { get; } = bundle;
    // An ANCS app-name exchange is usually present only in the first capture
    // for a bundle. Keep the reported name separate from the resolved label.
    readonly string reportedName = app.Trim();
    public string SourceKey { get; } = bundle.Length > 0 ? "id:" + bundle.ToLowerInvariant() : "name:" + app.Trim();
    public string App { get; private set; } = string.IsNullOrWhiteSpace(app) ? AppNames.Fallback(bundle) : app.Trim();
    internal static void ResolveNames(List<HistoryEntry> newestFirst)
    {
        var names = new Dictionary<string,string>();
        foreach (var item in newestFirst) {
            if (item.Bundle.Length == 0 || item.reportedName.Length == 0 ||
                item.reportedName.Equals(item.Bundle,StringComparison.OrdinalIgnoreCase) ||
                item.SourceKey.EndsWith("." + item.reportedName,StringComparison.Ordinal)) continue;
            names.TryAdd(item.SourceKey,item.reportedName);
        }
        foreach (var item in newestFirst) {
            if (item.Bundle.Length == 0) continue;
            if (!names.TryGetValue(item.SourceKey,out var label))
                names[item.SourceKey] = label = AppNames.Fallback(item.Bundle);
            if (label == item.App) continue;
            item.App = label;
            item.PropertyChanged?.Invoke(item, new(nameof(App)));
            item.PropertyChanged?.Invoke(item, new(nameof(AppCaption)));
            item.PropertyChanged?.Invoke(item, new(nameof(Heading)));
        }
    }
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public string Message { get; } = message;
    public bool Imported { get; } = imported;
    public bool Updated { get; } = updated;
    public byte Category { get; } = category;
    public string Origin => Imported ? "手机补存" : Updated ? "通知更新" : "实时接收";
    public string TimeText => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("MM/dd HH:mm");
    public string Timestamp => Time.ToString("yyyy-MM-dd  HH:mm:ss");
    public string Heading => Title.Length > 0 ? Title : App;
    public string Body => string.Join("\n", new[] { Subtitle, Message }.Where(x => x.Length > 0));
    string? preview;
    public string Preview => preview ??= Body.Length > 0 ? string.Join(" ",
        new[] { Subtitle, Message }.Where(x => x.Length > 0).Select(x => WeChatTokens.Display(Bundle, x).ReplaceLineEndings(" ")))
        : Bundle == "" ? "仅收到通知事件" : "无正文";
    NoticeBadge? badge;
    public NoticeBadge Badge => badge ??= new(new Notice(0, App, Title, "", Category, Bundle));
    public bool Matches(string filter, string term) =>
        (filter == "" || SourceKey == filter) && (term == "" || new[] {Title, Subtitle, App, reportedName, Message, Bundle}
            .Any(s => s.Contains(term, StringComparison.OrdinalIgnoreCase)));

    public static HistoryEntry? Read(string path)
    {
        try {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            bool imported = (root.GetProperty("EventFlags").GetByte() & 4) != 0;
            var date = root.TryGetProperty("NotificationDate", out var d) && d.ValueKind == JsonValueKind.String && d.TryGetDateTime(out var original)
                ? original : root.GetProperty("ReceivedAt").GetDateTimeOffset().LocalDateTime;
            var attrs = new Dictionary<string,string>();
            foreach (var exchange in root.GetProperty("Exchanges").EnumerateArray())
                foreach (var pair in exchange.GetProperty("Attributes").EnumerateObject())
                    attrs[pair.Name] = pair.Value.GetString() ?? "";
            string id = attrs.GetValueOrDefault("AppIdentifier", "").Trim();
            string app = attrs.GetValueOrDefault("DisplayName", "");
            return new(path, date, id, app, attrs.GetValueOrDefault("Title",""),
                attrs.GetValueOrDefault("Subtitle",""), attrs.GetValueOrDefault("Message",""),
                imported, root.GetProperty("EventID").GetByte() == 1, root.GetProperty("CategoryID").GetByte());
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) {
            return null;
        }
    }
    public static List<HistoryEntry> Load()
    {
        if (!Directory.Exists(Capture.Folder)) return new();
        return Directory.EnumerateFiles(Capture.Folder,"*.json").Select(Read).OfType<HistoryEntry>()
            .OrderByDescending(x => x.Time).ThenByDescending(x => x.Path).ToList();
    }
}

// Notification UIDs are scoped to one connection. Match time and attributes for manual imports,
// consuming each match at most once so identical same-second messages remain distinct.
internal sealed class HistoryLookup
{
    readonly Dictionary<(string,string,string,string), List<HistoryEntry>> known;
    public HistoryLookup(List<HistoryEntry> items) => known = items
        .GroupBy(e => (e.Bundle,e.Title,e.Subtitle,e.Message)).ToDictionary(g=>g.Key,g=>g.ToList());
    public bool AlreadyImported(DateTime date, string[] fields)
    {
        var key = (fields[0],fields[1],fields[2],fields[3]);
        if (!known.TryGetValue(key, out var entries)) return false;
        int index = entries.FindIndex(e => e.Imported ? e.Time == date : Math.Abs((e.Time - date).TotalSeconds) <= 5);
        if (index < 0) return false;
        entries.RemoveAt(index);
        return true;
    }
}

