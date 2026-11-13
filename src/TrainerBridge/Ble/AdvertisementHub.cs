using System.Collections.Concurrent;
using Windows.Devices.Bluetooth.Advertisement;
using TrainerBridge.Core;

namespace TrainerBridge.Ble;

/// <summary>
/// One shared passive BLE scanner. Links of devices that sleep (Click, power meter) wait here until their device
/// advertises, instead of keeping a connection attempt to an absent device open.
/// </summary>
static class AdvertisementHub
{
    static readonly object Gate = new();
    static readonly ConcurrentDictionary<ulong, DateTime> LastSeen = new();
    static readonly ConcurrentDictionary<ulong, TaskCompletionSource> Waiters = new();
    static BluetoothLEAdvertisementWatcher? _watcher;

    /// <summary>Log advertisements of the devices being waited for (test commands).</summary>
    public static bool Verbose { get; set; }

    public static async Task WaitSeenAsync(ulong address, string label, CancellationToken ct)
    {
        EnsureStarted();
        if (LastSeen.TryGetValue(address, out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(4)) return;
        var tcs = Waiters.GetOrAdd(address, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Log.Info($"{label}: waiting for it to wake up (advertising)");
        await tcs.Task.WaitAsync(ct);
        Log.Info($"{label}: advertising");
    }

    static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_watcher is { Status: BluetoothLEAdvertisementWatcherStatus.Started or BluetoothLEAdvertisementWatcherStatus.Created }) return;
            _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
            _watcher.Received += (_, e) =>
            {
                if (Verbose && Waiters.ContainsKey(e.BluetoothAddress))
                {
                    var md = string.Join(" | ", e.Advertisement.ManufacturerData.Select(m => $"{m.CompanyId:X4}: {Log.Hex(m.Data.ToArray())}"));
                    Log.Info($"advert {e.BluetoothAddress:X12} {e.AdvertisementType} rssi {e.RawSignalStrengthInDBm} name '{e.Advertisement.LocalName}' md [{md}]");
                }
                LastSeen[e.BluetoothAddress] = DateTime.UtcNow;
                if (Waiters.TryRemove(e.BluetoothAddress, out var w)) w.TrySetResult();
            };
            _watcher.Stopped += (sender, e) =>
            {
                Log.Warn($"scanner stopped ({e.Error}), restarting");
                _ = Task.Delay(2000).ContinueWith(_ => { lock (Gate) { try { _watcher?.Start(); } catch { } } });
            };
            _watcher.Start();
        }
    }
}
