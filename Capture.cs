using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Inow;

// Live recording and explicit imports are independent. Keep message contents out of diagnostics.
internal static class Capture
{
    public static string Folder { get; internal set; } = Path.Combine(AppData.Folder, "Samples");
    public static bool AutoSave { get; set; } = true;
    public static event Action<string>? Saved;
    public static event Action? WriteFailed;
    public static bool History { get; private set; }
    public static bool SnapshotRequested { get; set; }
    public static bool Active { get; private set; }
    static readonly object fileGate = new();
    static readonly object summaryGate = new();
    static int generation;
    public static void Start(bool history = false)
    {
        generation++;
        Active = SnapshotRequested = true;
        History = history;
    }
    public static void Stop() { Active = SnapshotRequested = History = false; generation++; }

    internal sealed class Sample(byte[] evt, DateTimeOffset time)
    {
        readonly int session = generation;
        readonly bool historical = (evt[1] & 4) != 0;
        string? file;
        bool persisted;
        public bool HasData => exchanges.Count != 0;
        readonly List<object> exchanges = new();
        public DateTime? NotificationDate { get; set; }
        public void Add(byte[] command, byte[] response, string[] values)
        {
            var fields = new Dictionary<string,string>();
            string[] names = command[0] == 1 ? ["DisplayName"] : command[5] == 5 ? ["Date"] : ["AppIdentifier","Title","Subtitle","Message"];
            for (int i = 0; i < values.Length; i++) fields[names[i]] = values[i];
            exchanges.Add(new {
                Command = command[0] == 1 ? "GetAppAttributes" : "GetNotificationAttributes",
                ControlPointHex = Convert.ToHexString(command),
                DataSourceHex = Convert.ToHexString(response),
                Attributes = fields
            });
        }
        internal string Json()
        {
            var packet = new {
                ReceivedAt = time,
                NotificationDate,
                Origin = (evt[1] & 4) != 0 ? "iPhone 已有通知（重连时回传）" : "实时通知",
                NotificationSourceHex = Convert.ToHexString(evt),
                EventID = evt[0], EventFlags = evt[1], CategoryID = evt[2], CategoryCount = evt[3],
                NotificationUID = BinaryPrimitives.ReadUInt32LittleEndian(evt.AsSpan(4)),
                Exchanges = exchanges
            };
            return JsonSerializer.Serialize(packet, new JsonSerializerOptions {
                WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        public bool Save()
        {
            if (historical ? !Active || session != generation : !AutoSave) return false;
            try {
                Directory.CreateDirectory(Folder);
                var stamp = NotificationDate ?? time.LocalDateTime;
                file ??= Path.Combine(Folder, $"{stamp:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json");
                string temporary = file + ".tmp";
                File.WriteAllText(temporary, Json(), Encoding.UTF8);
                lock (fileGate) {
                    // A notification is first saved as an event, then enriched by ANCS.
                    // A late reply must not recreate a record deleted in between.
                    if (persisted && !File.Exists(file)) {
                        File.Delete(temporary);
                        return false;
                    }
                    File.Move(temporary, file, true);
                    persisted = true;
                }
                Saved?.Invoke(file);
                if (HasData) Diagnostics.Log("local sample saved");
                return true;
            } catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) {
                WriteFailed?.Invoke();
                Diagnostics.Log("sample write unavailable");
                return false;
            }
        }
    }

    public static string Summary => Path.Combine(Folder, "历史通知.txt");
    internal static (HashSet<string> Removed, bool SummaryFailed) Delete(HistoryEntry[] entries)
    {
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Folder));
        foreach (var entry in entries) {
            string path = Path.GetFullPath(entry.Path);
            if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase)
                || !Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
            try {
                lock (fileGate) File.Delete(path);
                removed.Add(entry.Path);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        try {
            if (removed.Count > 0 && File.Exists(Summary)) RefreshSummary();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return (removed, true);
        }
        return (removed, false);
    }

    public static int RefreshSummary()
    {
        lock (summaryGate) return WriteSummary();
    }
    static int WriteSummary()
    {
        Directory.CreateDirectory(Folder);
        var text = new StringBuilder("INOW  /  本机已保存通知\r\n按时间倒序。来源为手机通知中心或实时接收。原始字段见同目录 JSON 文件。\r\n");
        int count = 0;
        foreach (var path in Directory.EnumerateFiles(Folder, "*.json").OrderByDescending(p => p)) {
            try {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                var date = root.TryGetProperty("NotificationDate", out var d) && d.ValueKind == JsonValueKind.String && d.TryGetDateTime(out var stamp)
                    ? stamp.ToString("yyyy-MM-dd HH:mm:ss") : "采集于 " + root.GetProperty("ReceivedAt").GetDateTimeOffset().ToString("yyyy-MM-dd HH:mm:ss");
                var values = new Dictionary<string,string>();
                foreach (var exchange in root.GetProperty("Exchanges").EnumerateArray())
                    foreach (var attr in exchange.GetProperty("Attributes").EnumerateObject())
                        values[attr.Name] = attr.Value.GetString() ?? "";
                string app = values.GetValueOrDefault("AppIdentifier", "");
                text.AppendLine().AppendLine($"{date}    {(Protocol.IsWeChat(app) ? "微信" : values.GetValueOrDefault("DisplayName", app))}");
                foreach (string field in new[] {"Title","Subtitle","Message"})
                    if (values.TryGetValue(field, out var value) && value.Length > 0) text.AppendLine(value);
                text.AppendLine($"原始文件  {Path.GetFileName(path)}");
                count++;
            } catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
        if (count > 0 || File.Exists(Summary)) File.WriteAllText(Summary, text.ToString(), Encoding.UTF8);
        return count;
    }
}
