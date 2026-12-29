using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Inow;

// The standard Battery Service is optional and independent of ANCS.
internal static class PhoneBattery
{
    internal static int? Decode(IBuffer? value)
    {
        if (value?.Length != 1) return null;
        using var reader = DataReader.FromBuffer(value);
        int level = reader.ReadByte();
        return level <= 100 ? level : null;
    }

    internal static async Task Watch(BluetoothLEDevice phone, Action<int?> changed, CancellationToken token)
    {
        var ui = Dispatcher.CurrentDispatcher;
        try {
            while (!token.IsCancellationRequested) {
                try {
                    await Observe();
                } catch (Exception e) when (!token.IsCancellationRequested) {
                    Diagnostics.Log($"battery unavailable 0x{e.HResult:X8}");
                }
                if (token.IsCancellationRequested) break;
                changed(null);
                await Task.Delay(TimeSpan.FromMinutes(2), token);
            }
        } catch (Exception) when (token.IsCancellationRequested) { }

        async Task Observe()
        {
            var result = await phone.GetGattServicesForUuidAsync(GattServiceUuids.Battery,
                BluetoothCacheMode.Uncached).AsTask(token);
            using var battery = result.Services?.FirstOrDefault();
            if (result.Services != null)
                foreach (var extra in result.Services.Skip(1)) extra.Dispose();
            if (battery == null) return;
            var opened = await battery.OpenAsync(GattSharingMode.SharedReadAndWrite).AsTask(token);
            if (opened is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened)) return;
            var chars = await battery.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel,
                BluetoothCacheMode.Uncached).AsTask(token);
            var level = chars.Characteristics?.FirstOrDefault();
            if (level == null) return;

            bool active = true;
            void OnChange(GattCharacteristic sender, GattValueChangedEventArgs args)
            {
                var percent = Decode(args.CharacteristicValue);
                ui.InvokeAsync(() => {
                    if (active && !token.IsCancellationRequested) changed(percent);
                });
            }
            level.ValueChanged += OnChange;
            try {
                bool subscribed = false;
                if (level.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)) {
                    var status = await level.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(token);
                    subscribed = status == GattCommunicationStatus.Success;
                }
                // Read on connection, then reconcile occasionally in case a notification was missed.
                while (!token.IsCancellationRequested) {
                    var reading = await level.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(token);
                    token.ThrowIfCancellationRequested();
                    if (reading.Status != GattCommunicationStatus.Success || Decode(reading.Value) is not int value) return;
                    changed(value);
                    Diagnostics.Log(subscribed ? "battery ready (notify)" : "battery ready (poll)");
                    await Task.Delay(TimeSpan.FromMinutes(subscribed ? 5 : 1), token);
                }
            } finally {
                active = false;
                level.ValueChanged -= OnChange;
            }
        }
    }
}
