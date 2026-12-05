using TrainerBridge.Ble;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;
using Windows.Devices.Bluetooth.Advertisement;

namespace TrainerBridge.Setup;

/// <summary>An active BLE scan into a <see cref="DeviceScan"/> (setup wizard, the scan command).</summary>
public sealed class DeviceScanner : IDisposable
{
    readonly BluetoothLEAdvertisementWatcher _watcher = new() { ScanningMode = BluetoothLEScanningMode.Active };

    /// <summary>What was seen so far (filled on a Bluetooth thread; the setup window reads it twice a second).</summary>
    public DeviceScan Scan { get; } = new();

    public DeviceScanner()
    {
        _watcher.Received += (_, e) =>
            Scan.Seen(e.BluetoothAddress, e.Advertisement.LocalName, Kind(e.Advertisement), e.RawSignalStrengthInDBm, DateTime.UtcNow);
    }

    public void Start()
    {
        try { _watcher.Start(); }
        catch (Exception ex) { Log.Warn($"scan: {ex.Message}"); }
    }

    public void Stop()
    {
        try { _watcher.Stop(); } catch { }
    }

    public static DeviceKind Kind(BluetoothLEAdvertisement ad) => DeviceScan.Classify(
        ad.ManufacturerData.Select(m => (m.CompanyId, m.Data.ToArray())),
        ftms: ad.ServiceUuids.Contains(Uuids.Short(0x1826)),
        power: ad.ServiceUuids.Contains(Uuids.Short(0x1818)),
        csc: ad.ServiceUuids.Contains(Uuids.Short(0x1816)));

    public void Dispose() => Stop();
}
