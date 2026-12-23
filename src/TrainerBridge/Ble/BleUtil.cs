using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using TrainerBridge.Core;

namespace TrainerBridge.Ble;

static class BleUtil
{
    /// <summary>"F8:E4:E9:00:00:00" (or with dashes / without separators) as a number; empty = 0 (not configured).</summary>
    public static ulong ParseAddress(string? address) =>
        string.IsNullOrWhiteSpace(address) ? 0 : Convert.ToUInt64(address.Trim().Replace(":", "").Replace("-", ""), 16);

    public static byte[] ToArray(this IBuffer buffer) => WindowsRuntimeBufferExtensions.ToArray(buffer);

    /// <summary>
    /// Gets one service, trying the cache first (fast) and then the device (slow, needs a connection). With the link, the
    /// question is asked again on a new link when the old one drops under it.
    /// </summary>
    public static async Task<GattDeviceService?> GetServiceAsync(BluetoothLEDevice dev, Guid uuid, CancellationToken ct, int rounds = 3, LinkWatch? link = null)
    {
        // The device may drop the link right after connecting and come back a moment later: a few rounds.
        for (int round = 0; round < rounds; round++)
        {
            foreach (var mode in new[] { BluetoothCacheMode.Cached, BluetoothCacheMode.Uncached })
            {
                ct.ThrowIfCancellationRequested();
                Task<GattDeviceServicesResult> Ask(CancellationToken c) => dev.GetGattServicesForUuidAsync(uuid, mode).AsTask(c);
                var r = link is null ? await Ask(ct)
                    : await link.AskAsync(Ask, ct, () => Log.Info($"{dev.Name}: service {Short(uuid)} ({mode}): the link dropped and is back, asking again"));
                if (r.Status == GattCommunicationStatus.Success && r.Services.Count > 0) return r.Services[0];
                Log.Info($"{dev.Name}: service {Short(uuid)} ({mode}): {r.Status}, {r.Services?.Count ?? 0} found");
                if (r.Status == GattCommunicationStatus.Success && mode == BluetoothCacheMode.Uncached) return null; // really absent
            }
            if (round + 1 < rounds) await Task.Delay(1000, ct);
        }
        return null;
    }

    public static async Task<Dictionary<Guid, GattCharacteristic>> GetCharacteristicsAsync(GattDeviceService svc, CancellationToken ct)
    {
        foreach (var mode in new[] { BluetoothCacheMode.Cached, BluetoothCacheMode.Uncached })
        {
            var r = await svc.GetCharacteristicsAsync(mode).AsTask(ct);
            if (r.Status == GattCommunicationStatus.Success && r.Characteristics.Count > 0)
                return r.Characteristics.GroupBy(c => c.Uuid).ToDictionary(g => g.Key, g => g.First());
        }
        throw new IOException($"no characteristics in service {svc.Uuid}");
    }

    /// <summary>Subscribes to notifications or indications (whichever the characteristic supports).</summary>
    public static async Task<bool> SubscribeAsync(GattCharacteristic c, CancellationToken ct)
    {
        var kind = c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : GattClientCharacteristicConfigurationDescriptorValue.Indicate;
        if (c.Uuid == Uuids.FtmsControlPoint || !c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
            kind = GattClientCharacteristicConfigurationDescriptorValue.Indicate;
        var status = await c.WriteClientCharacteristicConfigurationDescriptorAsync(kind).AsTask(ct);
        if (status != GattCommunicationStatus.Success) Log.Warn($"subscribe {c.Uuid}: {status}");
        return status == GattCommunicationStatus.Success;
    }

    public static string Short(Guid g) => Uuids.ToShort(g) is { } s ? s.ToString("X4") : g.ToString();
}
