using System.Globalization;

namespace TrainerBridge.Core.Setup;

/// <summary>What a Bluetooth advertisement says the device is.</summary>
public enum DeviceKind { Other, Trainer, PowerMeter, ClickRight, ClickLeft, Click, Play, Ride, Zwift, CadenceSensor }

/// <summary>
/// A device seen during a scan: its signal averaged over the recent advertisements (see <see cref="DeviceScan.Seen"/>)
/// and the name it gave last.
/// </summary>
public sealed record SeenDevice(ulong Address, string Name, DeviceKind Kind, short Rssi, int Count, DateTime LastUtc)
{
    public string AddressText => DeviceScan.Format(Address);

    public string KindText => DeviceScan.Describe(Kind);
}

/// <summary>
/// The devices that advertised during a scan (setup wizard, the scan command): what each one is, and the one to
/// suggest for each role (the strongest averaged signal).
/// </summary>
public sealed class DeviceScan
{
    public static string Describe(DeviceKind kind) => kind switch
    {
        DeviceKind.Trainer => "FTMS trainer",
        DeviceKind.PowerMeter => "power meter",
        DeviceKind.CadenceSensor => "cadence sensor",
        DeviceKind.ClickRight => "Zwift Click v2 right",
        DeviceKind.ClickLeft => "Zwift Click v2 left",
        DeviceKind.Click => "Zwift Click",
        DeviceKind.Play => "Zwift Play",
        DeviceKind.Ride => "Zwift Ride",
        DeviceKind.Zwift => "Zwift controller",
        _ => "",
    };

    readonly object _gate = new();
    readonly Dictionary<ulong, SeenDevice> _seen = new();

    const double RssiWeight = 0.25;

    /// <summary>Zwift's Bluetooth company id: the first byte of its manufacturer data tells the controller.</summary>
    public const ushort ZwiftCompany = 0x094A;

    /// <summary>
    /// The kind from an advertisement: a Zwift controller by its manufacturer data, else an FTMS trainer (service
    /// 0x1826) or a power meter (0x1818).
    /// </summary>
    public static DeviceKind Classify(IEnumerable<(ushort Company, byte[] Data)> manufacturer, bool ftms, bool power, bool csc = false)
    {
        foreach (var (company, data) in manufacturer)
        {
            if (company != ZwiftCompany || data.Length < 1) continue;
            return data[0] switch
            {
                0x0A => DeviceKind.ClickRight,
                0x0B => DeviceKind.ClickLeft,
                0x09 => DeviceKind.Click,
                0x02 or 0x03 => DeviceKind.Play,
                0x07 or 0x08 => DeviceKind.Ride,
                _ => DeviceKind.Zwift,
            };
        }
        if (ftms) return DeviceKind.Trainer;
        if (power) return DeviceKind.PowerMeter;
        if (csc) return DeviceKind.CadenceSensor;
        return DeviceKind.Other;
    }

    /// <summary>
    /// One advertisement. A kind once known stays (scan responses carry no services); the name likewise. The signal is
    /// a running average (each advertisement moves it a quarter of the way): one packet that happened to come through
    /// strong or weak does not decide which device is the nearest.
    /// </summary>
    public void Seen(ulong address, string? name, DeviceKind kind, short rssi, DateTime utc)
    {
        lock (_gate)
        {
            if (_seen.TryGetValue(address, out var old))
                _seen[address] = old with
                {
                    Name = string.IsNullOrEmpty(name) ? old.Name : name,
                    Kind = old.Kind != DeviceKind.Other ? old.Kind : kind,
                    Rssi = (short)Math.Round(old.Rssi + (rssi - old.Rssi) * RssiWeight),
                    Count = old.Count + 1,
                    LastUtc = utc,
                };
            else
                _seen[address] = new SeenDevice(address, name ?? "", kind, rssi, 1, utc);
        }
    }

    /// <summary>Everything seen: the known kinds first, then by signal.</summary>
    public IReadOnlyList<SeenDevice> Devices
    {
        get
        {
            lock (_gate)
                return _seen.Values.OrderBy(d => d.Kind == DeviceKind.Other).ThenBy(d => d.Kind).ThenByDescending(d => d.Rssi).ToList();
        }
    }

    public IReadOnlyList<SeenDevice> OfKind(DeviceKind kind) => Devices.Where(d => d.Kind == kind).ToList();

    /// <summary>The one to suggest: the strongest averaged signal of that kind.</summary>
    public SeenDevice? Best(DeviceKind kind) => OfKind(kind).OrderByDescending(d => d.Rssi).FirstOrDefault();

    public static string Format(ulong address) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((address >> (8 * (5 - i))) & 0xFF).ToString("X2")));

    /// <summary>"F8:E4:E9:01:02:03", with or without separators; null when it is not a Bluetooth address.</summary>
    public static ulong? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = text.Trim().Replace(":", "").Replace("-", "");
        if (hex.Length != 12 || !ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        return v;
    }

    /// <summary>
    /// True when both strings name the same device: either a 48-bit Bluetooth address (Windows) or a CoreBluetooth UUID
    /// (macOS).
    /// </summary>
    public static bool SameAddress(string? a, string? b)
    {
        if (Parse(a) is { } ma && Parse(b) is { } mb) return ma == mb;
        if (Guid.TryParse(a?.Trim(), out var ga) && Guid.TryParse(b?.Trim(), out var gb)) return ga == gb;
        return false;
    }
}
