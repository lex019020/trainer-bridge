using System.Runtime.InteropServices;
using CoreBluetooth;
using Foundation;
using TrainerBridge.Core;

namespace TrainerBridge.Mac.Ble;

static class BleUuid
{
    public static readonly Guid BatteryService = Uuids.Short(0x180F);
    public static readonly Guid BatteryLevel = Uuids.Short(0x2A19);

    public static CBUUID ToCbuuid(Guid g) =>
        Uuids.ToShort(g) is { } s
            ? CBUUID.FromString(s.ToString("X4"))
            : CBUUID.FromString(g.ToString());

    public static Guid? ToGuid(CBUUID? uuid)
    {
        if (uuid is null) return null;
        var s = uuid.Uuid;
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (s.Length == 4 && ushort.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var shortId))
            return Uuids.Short(shortId);
        if (s.Length == 8 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var id32))
            return new Guid($"{id32:x8}-0000-1000-8000-00805f9b34fb");
        return Guid.TryParse(s, out var g) ? g : null;
    }

    public static Guid? ParsePeripheralId(string? address) =>
        Guid.TryParse(address?.Trim(), out var g) && g != Guid.Empty ? g : null;

    public static Guid? FromNSUuid(NSUuid? id) =>
        id is not null && Guid.TryParse(id.AsString(), out var g) ? g : null;

    public static byte[] ToBytes(NSData? data)
    {
        if (data is null || data.Length == 0) return [];
        var bytes = new byte[(int)data.Length];
        Marshal.Copy(data.Bytes, bytes, 0, bytes.Length);
        return bytes;
    }

    public static string Short(CBUUID? uuid) => uuid?.Uuid ?? "?";
}
