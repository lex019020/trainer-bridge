using TrainerBridge.Ble;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;
using Windows.Devices.Bluetooth.Advertisement;

namespace TrainerBridge.Setup;

/// <summary>An active BLE scan into a <see cref="DeviceScan"/> (setup wizard, the scan command).</summary>
public sealed class DeviceScanner : IDisposable
{
    readonly BluetoothLEAdvertisementWatcher _watcher = new() { ScanningMode = BluetoothLEScanningMode.Active };

    public DeviceScan Scan { get; } = new();

    /// <summary>An advertisement arrived (on a Bluetooth thread).</summary>
    public event Action? Changed;

    public DeviceScanner()
    {
        _watcher.Received += (_, e) =>
        {
            Scan.Seen(e.BluetoothAddress, e.Advertisement.LocalName, Kind(e.Advertisement), e.RawSignalStrengthInDBm, DateTime.UtcNow);
            Changed?.Invoke();
        };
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
        power: ad.ServiceUuids.Contains(Uuids.Short(0x1818)));

    public void Dispose() => Stop();
}
