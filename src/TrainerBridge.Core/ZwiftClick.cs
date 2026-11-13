namespace TrainerBridge.Core;

[Flags]
public enum ClickButtons
{
    None = 0,
    Plus = 1,
    B = 2,
    A = 4,
    Y = 8,
    Z = 16,
}

/// <summary>Zwift Click v2, right puck, without the Zwift unlock: handshake and button frames.</summary>
public static class ZwiftClick
{
    public static readonly Guid Service = Uuids.Short(0xFC82);
    public static readonly Guid ServiceAlt = new("00000001-19ca-4651-86e5-fa29dcdd09d1");
    public static readonly Guid Async = new("00000002-19ca-4651-86e5-fa29dcdd09d1");   // notify: button frames
    public static readonly Guid SyncRx = new("00000003-19ca-4651-86e5-fa29dcdd09d1");  // write without response
    public static readonly Guid SyncTx = new("00000004-19ca-4651-86e5-fa29dcdd09d1");  // indicate: replies

    /// <summary>"RideOn" followed by 02 03, the right Click v2 handshake.</summary>
    public static readonly byte[] Handshake = [0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x03];

    public const byte OpControllerNotification = 0x23;
    public const byte OpBattery = 0x19;
    public const byte OpEmpty = 0x15;

    // Button bits are 0 while pressed. Two published tables disagree for Z and "+", so both bits are accepted.
    const uint BitA = 0x10, BitB = 0x20, BitY = 0x40, BitZ = 0x80 | 0x100, BitPlus = 0x1000 | 0x2000;

    public static bool IsHandshakeReply(ReadOnlySpan<byte> b) => b.Length >= 6 && b[..6].SequenceEqual(Handshake.AsSpan(0, 6));

    /// <summary>Button map from a CONTROLLER_NOTIFICATION frame (opcode 0x23, protobuf field 1 varint), or null.</summary>
    public static uint? ButtonMap(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2 || frame[0] != OpControllerNotification) return null;
        return Protobuf.Varint(frame[1..], field: 1) is { } v ? (uint)v : null;
    }

    /// <summary>Battery percent from a BATTERY_NOTIF frame (opcode 0x19, protobuf field 2), or null.</summary>
    public static int? Battery(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 2 || frame[0] != OpBattery) return null;
        return Protobuf.Varint(frame[1..], field: 2) is { } v ? (int)v : null;
    }

    public static ClickButtons Pressed(uint buttonMap)
    {
        uint down = ~buttonMap;
        var r = ClickButtons.None;
        if ((down & BitPlus) != 0) r |= ClickButtons.Plus;
        if ((down & BitB) != 0) r |= ClickButtons.B;
        if ((down & BitA) != 0) r |= ClickButtons.A;
        if ((down & BitY) != 0) r |= ClickButtons.Y;
        if ((down & BitZ) != 0) r |= ClickButtons.Z;
        return r;
    }
}

/// <summary>Turns repeated button-state frames into press and release events.</summary>
public sealed class ClickEdgeDetector
{
    ClickButtons _held;

    public ClickButtons Held => _held;
    /// <summary>Buttons released by the last <see cref="Feed"/>.</summary>
    public ClickButtons Released { get; private set; }

    /// <summary>Returns the buttons newly pressed in this frame.</summary>
    public ClickButtons Feed(ClickButtons pressed)
    {
        var rising = pressed & ~_held;
        Released = _held & ~pressed;
        _held = pressed;
        return rising;
    }

    /// <summary>Forgets held buttons; returns the ones that were held (to release them).</summary>
    public ClickButtons Reset()
    {
        var was = _held;
        _held = ClickButtons.None;
        Released = ClickButtons.None;
        return was;
    }
}

/// <summary>Just enough protobuf to read varint fields.</summary>
public static class Protobuf
{
    public static ulong? Varint(ReadOnlySpan<byte> msg, int field)
    {
        int p = 0;
        while (p < msg.Length)
        {
            if (!ReadVarint(msg, ref p, out var key)) return null;
            int f = (int)(key >> 3), wire = (int)(key & 7);
            switch (wire)
            {
                case 0:
                    if (!ReadVarint(msg, ref p, out var v)) return null;
                    if (f == field) return v;
                    break;
                case 1: p += 8; break;
                case 2:
                    if (!ReadVarint(msg, ref p, out var len)) return null;
                    p += (int)len;
                    break;
                case 5: p += 4; break;
                default: return null;
            }
        }
        return null;
    }

    static bool ReadVarint(ReadOnlySpan<byte> b, ref int p, out ulong value)
    {
        value = 0;
        for (int shift = 0; shift < 64 && p < b.Length; shift += 7)
        {
            byte x = b[p++];
            value |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) return true;
        }
        return false;
    }
}
