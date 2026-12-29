using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Threading;

namespace Inow;

internal enum WeChatMode { Hidden, Sender, Full }

internal static class Protocol
{
    public const string PrivateTitle = "收到一条新消息";
    internal static bool IsWeChat(string app) =>
        app.Equals("com.tencent.xin", StringComparison.OrdinalIgnoreCase) ||
        app.StartsWith("com.tencent.xin.", StringComparison.OrdinalIgnoreCase);

    // ANCS has no sender field. Use a short, unambiguous notification title
    // only; never try to extract a name from the message or subtitle.
    static string[] WeChatSummary(string title)
    {
        var name = title.Trim();
        if (name.Length is 0 or > 48 || name.Any(char.IsControl) ||
            name.IndexOfAny([':', '：', '。', '！', '？', '…', '\uFFFD']) >= 0 ||
            name.Equals("WeChat", StringComparison.OrdinalIgnoreCase) ||
            name is "微信" or "通知" or "新消息" or "微信通知" ||
            name.Contains("条新消息") || name.Contains("登录") || name.Contains("群聊") ||
            name.Contains("New message", StringComparison.OrdinalIgnoreCase))
            name = PrivateTitle;
        return ["com.tencent.xin", name, "", ""];
    }

    public static async Task<string[]?> Fetch(uint id, WeChatMode mode,
        Func<byte[], int, Task<string[]?>> read)
    {
        byte[] command = Request(id);
        if (mode != WeChatMode.Full) {
            // Attribute 0 = app ID, 1 = title plus two-byte length limit.
            // Neither restricted mode asks WeChat for subtitle or body.
            bool sender = mode == WeChatMode.Sender;
            var source = sender ? await read(command[..9], 2) : await read(command[..6], 1);
            if (source == null || string.IsNullOrWhiteSpace(source[0])) return null;
            if (IsWeChat(source[0])) return WeChatSummary(sender ? source[1] : "");
        }
        var values = await read(command, 4);
        if (mode != WeChatMode.Full && values != null && IsWeChat(values[0])) return WeChatSummary("");
        return values;
    }

    public static bool ShouldFetch(byte eventType, byte flags) =>
        eventType is 0 or 1 && (flags & 4) == 0;

    public static byte[] Request(uint id)
    {
        // App identifier, title (192 bytes), subtitle (192), message (1024).
        byte[] cmd = [0, 0, 0, 0, 0, 0, 1, 192, 0, 2, 192, 0, 3, 0, 4];
        BinaryPrimitives.WriteUInt32LittleEndian(cmd.AsSpan(1), id);
        return cmd;
    }

    public static string[]? Decode(byte[] data, byte[] header, int fields, byte firstAttribute = 0)
    {
        if (data.Length < header.Length) return null;
        if (!data.AsSpan(0, header.Length).SequenceEqual(header)) throw new InvalidDataException();
        int pos = header.Length;
        var values = new string[fields];
        for (int i = 0; i < fields; ++i) {
            if (pos + 3 > data.Length) return null;
            if (data[pos] != firstAttribute + i) throw new InvalidDataException();
            int len = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 1));
            pos += 3;
            if (pos + len > data.Length) return null;
            values[i] = Encoding.UTF8.GetString(data, pos, len).TrimEnd('\0').Trim();
            pos += len;
        }
        return values;
    }
}

// Each connection owns its own queues. ANCS notification IDs only live for one session.
internal sealed class Ancs(StackHost host, Action<string> status, bool checkLink, WeChatMode weChatMode,
    Action<int?> batteryChanged)
{
    static readonly Guid Service = new("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    static readonly Guid Events = new("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    static readonly Guid Control = new("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    static readonly Guid Data = new("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Channel<byte[]> fragments = Channel.CreateUnbounded<byte[]>();
    readonly Channel<(uint id, byte category, long serial, Capture.Sample? sample)> requests =
        Channel.CreateUnbounded<(uint, byte, long, Capture.Sample?)>();
    readonly List<(byte[] bytes, DateTimeOffset received)> snapshot = new();
    Capture.Sample? recording;
    readonly Dictionary<uint, long> pending = new();
    readonly Dictionary<string, string> apps = new(StringComparer.OrdinalIgnoreCase);
    long serial;
    int existing;
    CancellationToken token;
    GattCharacteristic control = null!;

    public static async Task<DeviceInformation[]> Paired()
    {
        var devices = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true));
        return devices.Where(d => !string.IsNullOrWhiteSpace(d.Name)).ToArray();
    }

    public async Task Listen(string deviceId, CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        token = session.Token;
        try {
            Diagnostics.Log("open selected device");
            using var phone = await BluetoothLEDevice.FromIdAsync(deviceId)
                ?? throw new IOException("请检查蓝牙配对和访问权限");
            token.ThrowIfCancellationRequested();
            Diagnostics.Log($"device {phone.ConnectionStatus} access={phone.DeviceAccessInformation.CurrentStatus}");
            var result = await phone.GetGattServicesForUuidAsync(Service, BluetoothCacheMode.Uncached);
            Diagnostics.Log($"ANCS {result.Status} count={result.Services?.Count} error={result.ProtocolError}");
            token.ThrowIfCancellationRequested();
            using var service = result.Services?.FirstOrDefault() ?? throw new IOException(
                result.Status switch {
                    GattCommunicationStatus.Success => "已连接，等待 iPhone 提供通知服务",
                    GattCommunicationStatus.AccessDenied => "通知服务访问受限，将自动重试",
                    _ => "iPhone 暂时不可达，将自动重连"
                });
            // An implicit open can return AccessDenied after Windows reconnects
            // while another client is using the same ANCS service.
            var opened = await service.OpenAsync(GattSharingMode.SharedReadAndWrite);
            Diagnostics.Log($"ANCS shared open {opened}");
            token.ThrowIfCancellationRequested();
            if (opened is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
                throw new IOException(opened switch {
                    GattOpenStatus.SharingViolation => "通知服务正被占用，将自动重试",
                    GattOpenStatus.AccessDenied => "通知服务访问受限，将自动重试",
                    _ => "正在等待 iPhone 通知服务恢复"
                });
            using var connection = service.Session;
            var chars = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
            Diagnostics.Log($"characteristics {chars.Status} count={chars.Characteristics?.Count} error={chars.ProtocolError}");
            token.ThrowIfCancellationRequested();
            if (chars.Status != GattCommunicationStatus.Success)
                throw new IOException(chars.Status == GattCommunicationStatus.AccessDenied
                    ? "已连接，通知通道访问受限，将自动重试"
                    : "通知通道暂不可用，将自动重连");
            GattCharacteristic Find(Guid id) => chars.Characteristics?.FirstOrDefault(c => c.Uuid == id)
                ?? throw new IOException("通知通道尚未就绪，将自动重试");
            var events = Find(Events);
            var data = Find(Data);
            control = Find(Control);
            void Disconnect(BluetoothLEDevice source, object sender)
            {
                if (source.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                    ui.InvokeAsync(() => { if (!token.IsCancellationRequested) session.Cancel(); });
            }
            phone.ConnectionStatusChanged += Disconnect;
            data.ValueChanged += OnData;
            events.ValueChanged += OnEvent;
            Task battery = Task.CompletedTask;
            try {
                if (connection.CanMaintainConnection) connection.MaintainConnection = true;
                if (phone.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                    throw new IOException("iPhone 已断开，将自动重连");
                await Subscribe(data);
                // Repeating Notify can succeed without establishing a fresh ANCS
                // session when the device is still connected to Windows.
                token.ThrowIfCancellationRequested();
                var reset = await events.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None);
                Diagnostics.Log($"reset event subscription {reset.Status} error={reset.ProtocolError}");
                await Subscribe(events);
                token.ThrowIfCancellationRequested();
                if (checkLink) {
                    // Fetch only the display name of the built-in Messages app, never a message.
                    Diagnostics.Log("probe built-in app display name");
                    var response = await Read([1, .. Encoding.UTF8.GetBytes("com.apple.MobileSMS"), 0, 0], 1);
                    Diagnostics.Log(response is { Length: 1 } && response[0].Length > 0
                        ? "probe passed" : "probe unavailable");
                }
                token.ThrowIfCancellationRequested();
                Diagnostics.Log("ready");
                if (serial == 0) status(existing > 0 ? "通知通道正常 · 等待新通知" : "已订阅 · 等待新通知 · " + phone.Name);
                battery = PhoneBattery.Watch(phone, batteryChanged, token);
                if (Capture.SnapshotRequested && Capture.Active) {
                    if (Capture.History) await ExportHistory();
                    else await ExportOneExisting();
                }
                await ProcessQueue();
            } finally {
                session.Cancel();
                phone.ConnectionStatusChanged -= Disconnect;
                data.ValueChanged -= OnData;
                events.ValueChanged -= OnEvent;
                if (connection.CanMaintainConnection) connection.MaintainConnection = false;
                await battery;
            }
        } finally { session.Cancel(); }
    }

    async Task Subscribe(GattCharacteristic c)
    {
        token.ThrowIfCancellationRequested();
        var response = await c.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify);
        Diagnostics.Log($"subscribe {(c.Uuid == Events ? "events" : "data")} {response.Status} error={response.ProtocolError}");
        if (response.Status != GattCommunicationStatus.Success)
            throw new IOException("通知订阅暂时失败，将自动重试");
        if (checkLink) {
            var config = await c.ReadClientCharacteristicConfigurationDescriptorAsync();
            Diagnostics.Log($"subscription readback {(c.Uuid == Events ? "events" : "data")} {config.Status} {config.ClientCharacteristicConfigurationDescriptor}");
        }
    }

    static byte[] Bytes(IBuffer buffer)
    {
        using var reader = DataReader.FromBuffer(buffer);
        byte[] bytes = new byte[reader.UnconsumedBufferLength];
        reader.ReadBytes(bytes);
        return bytes;
    }

    void OnData(GattCharacteristic sender, GattValueChangedEventArgs args) {
        Diagnostics.Log("data fragment");
        fragments.Writer.TryWrite(Bytes(args.CharacteristicValue));
    }

    void OnEvent(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = Bytes(args.CharacteristicValue);
        if (bytes.Length != 8) {
            Diagnostics.Log($"unexpected event size={bytes.Length}");
            return;
        }
        ui.InvokeAsync(() => {
            if (token.IsCancellationRequested) return;
            if (bytes[0] <= 1 && (bytes[1] & 4) != 0) {
                if (Capture.SnapshotRequested && Capture.Active)
                    snapshot.Add((bytes, DateTimeOffset.Now));
                if (++existing == 1) {
                    Diagnostics.Log("notification source active; skipping existing notifications");
                    if (serial == 0) status("通知通道正常 · 等待新通知");
                }
                return;
            }
            Diagnostics.Log($"event type={bytes[0]}");
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            if (bytes[0] == 2) {
                pending.Remove(id);
                host.Remove(id);
                return;
            }
            // Never replay notifications already present when the phone connected.
            // A grouped notification can receive new text after the first popup expires.
            if (!Protocol.ShouldFetch(bytes[0], bytes[1])) return;
            status($"已收到通知 · {DateTime.Now:HH:mm:ss}");
            pending[id] = ++serial;
            // Persist the event immediately, even if a rapid update, dismissal or
            // disconnect prevents the original attributes from being fetched.
            var sample = Capture.AutoSave ? new Capture.Sample(bytes, DateTimeOffset.Now) : null;
            sample?.Save();
            requests.Writer.TryWrite((id, bytes[2], serial, sample));
        });
    }


    async Task ExportHistory()
    {
        int saved = 0;
        var dated = new List<(DateTime date, uint id, Capture.Sample sample)>();
        try {
            // Collect the initial burst without replaying old alerts.
            for (int i = 0; i < 30; i++) {
                int before = existing;
                await Task.Delay(400, token);
                if (existing == before && (existing > 0 || i >= 5)) break;
            }
            Capture.SnapshotRequested = false;
            foreach (var item in snapshot.DistinctBy(x => BinaryPrimitives.ReadUInt32LittleEndian(x.bytes.AsSpan(4)))) {
                if (!Capture.Active || !Capture.History) break;
                await DrainLive();
                token.ThrowIfCancellationRequested();
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(item.bytes.AsSpan(4));
                var command = Protocol.Request(id)[..6];
                command[5] = 5;
                recording = new Capture.Sample(item.bytes, item.received);
                var reply = await Read(command, 1);
                if (reply != null && DateTime.TryParseExact(reply[0], "yyyyMMdd'T'HHmmss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) {
                    recording.NotificationDate = date;
                    dated.Add((date, id, recording));
                }
                recording = null;
            }
            var known = await Task.Run(() => new HistoryLookup(HistoryEntry.Load()), token);
            foreach (var item in dated.OrderByDescending(x => x.date)) {
                if (!Capture.Active || !Capture.History) break;
                await DrainLive();
                token.ThrowIfCancellationRequested();
                recording = item.sample;
                var fields = await Protocol.Fetch(item.id, weChatMode, Read);
                token.ThrowIfCancellationRequested();
                if (fields != null && !known.AlreadyImported(item.date, fields) && recording.Save()) saved++;
                recording = null;
            }
            Diagnostics.Log($"history received={snapshot.Count} dated={dated.Count} saved={saved}");
            if (Capture.History && !token.IsCancellationRequested) {
                Capture.Stop();
                if (saved > 0) {
                    try { Capture.RefreshSummary(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Log("summary unavailable"); }
                }
                host.Push(new(-14, "INOW", saved > 0 ? $"已保存 {saved} 条历史通知" : "没有新的可补存通知",
                    saved > 0 ? "左键点击托盘图标，打开通知中心。" : "只能补存手机通知中心仍在共享的通知。"));
            }
        } finally {
            snapshot.Clear();
            recording = null;
            if (token.IsCancellationRequested && Capture.History && Capture.Active) Capture.SnapshotRequested = true;
        }
    }

    // Only on an explicit sample run. Avoid disturbing or replaying any existing alerts.
    async Task ExportOneExisting()
    {
        try {
            await Task.Delay(2400, token);
            Capture.SnapshotRequested = false;
            Capture.Sample? fallback = null;
            foreach (var item in snapshot.ToArray().Reverse()) {
                if (!Capture.Active || Capture.History) break;
                await DrainLive();
                uint uid = BinaryPrimitives.ReadUInt32LittleEndian(item.bytes.AsSpan(4));
                recording = new Capture.Sample(item.bytes, item.received);
                var command = Protocol.Request(uid);
                var info = await Read(command[..6], 1);
                if (info != null) fallback ??= recording;
                if (info == null || !Protocol.IsWeChat(info[0])) continue;
                if (weChatMode != WeChatMode.Hidden) await Read(command[..9], 2);
                if (recording.Save()) Capture.Stop();
                return;
            }
            // A real event header is still useful if the phone has no WeChat items.
            if (snapshot.Count > 0 && Capture.Active && !Capture.History)
                if ((fallback ?? new Capture.Sample(snapshot[^1].bytes, snapshot[^1].received)).Save()) Capture.Stop();
        } finally {
            snapshot.Clear();
            recording = null;
            if (!token.IsCancellationRequested && Capture.Active && !Capture.History) {
                host.Push(new(-14, "INOW", "本次没有可导出的通知", "请确认 iPhone 通知中心仍有可共享的通知。"));
                Capture.Stop();
            }
        }
    }

    async Task<string[]?> Read(byte[] command, int fields)
    {
        token.ThrowIfCancellationRequested();
        // Other ANCS clients on this PC may also cause Data Source notifications.
        while (fragments.Reader.TryRead(out _)) { }
        var result = await control.WriteValueWithResultAsync(command.AsBuffer(), GattWriteOption.WriteWithResponse);
        bool appName = command[0] == 1;
        Diagnostics.Log($"request {(appName ? "app" : "notification")} {result.Status} error={result.ProtocolError}");
        if (result.Status == GattCommunicationStatus.ProtocolError && result.ProtocolError is >= 0xA0 and <= 0xA3)
            return null; // e.g. phone removed the notification before the request
        if (result.Status != GattCommunicationStatus.Success) throw new IOException("读取失败，正在重新连接");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(appName ? 2 : 4));
        using var stream = new MemoryStream();
        byte[] header = command[..(appName ? command.Length - 1 : 5)];
        while (stream.Length < 8192) {
            byte[] chunk;
            try { chunk = await fragments.Reader.ReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                Diagnostics.Log("attribute timeout");
                return null;
            }
            if (chunk.AsSpan().StartsWith(header)) stream.SetLength(0);
            stream.Write(chunk);
            try {
                if (Protocol.Decode(stream.ToArray(), header, fields, appName ? (byte)0 : command[5]) is { } values) {
                    if (recording != null) {
                        // Store only the requested tuples, not any unrelated trailing bytes.
                        var raw = stream.ToArray();
                        int end = header.Length;
                        for (int i = 0; i < fields; i++)
                            end += 3 + BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(end + 1));
                        recording.Add(command, raw[..end], values);
                    }
                    Diagnostics.Log("decoded");
                    return values;
                }
            } catch (InvalidDataException) {
                Diagnostics.Log("unrelated or malformed response skipped");
                stream.SetLength(0);
            }
        }
        return null;
    }

    async Task ProcessQueue()
    {
        while (await requests.Reader.WaitToReadAsync(token)) await DrainLive();
    }

    async Task DrainLive()
    {
        while (requests.Reader.TryRead(out var entry)) {
            var id = entry.id;
            if (pending.GetValueOrDefault(id) != entry.serial) continue;
            recording = entry.sample;
            try {
                var values = await Protocol.Fetch(id, weChatMode, Read);
                token.ThrowIfCancellationRequested();
                if (pending.GetValueOrDefault(id) != entry.serial) continue;
                if (values == null) {
                    pending.Remove(id);
                    Diagnostics.Log("no details available");
                    if (!host.Contains(id)) host.Push(new(id, "iPhone", "收到新通知", "请在手机上查看详情。", entry.category));
                    continue;
                }
                string app = values[0];
                if (!AppNames.Known.TryGetValue(app, out var name) && !apps.TryGetValue(app, out name)) {
                    name = AppNames.Fallback(app);
                    if (app.Length > 0 && app.Length < 240) {
                        byte[] command = [1, .. Encoding.UTF8.GetBytes(app), 0, 0];
                        var display = await Read(command, 1);
                        if (display != null && !string.IsNullOrWhiteSpace(display[0])) name = display[0].Trim();
                    }
                    apps[app] = name;
                }
                token.ThrowIfCancellationRequested();
                if (pending.GetValueOrDefault(id) != entry.serial) continue;
                pending.Remove(id);
                host.Push(new(id, name.Length > 0 ? name : "iPhone",
                    values[1].Length > 0 ? values[1] : "新通知", values[3], entry.category, app, values[2]));
            } finally {
                if (recording?.HasData == true) recording.Save();
                recording = null;
            }
        }
    }
}
