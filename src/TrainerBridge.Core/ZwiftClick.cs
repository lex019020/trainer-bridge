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
    // the left puck: a pad of four arrows and "−"
    Left = 32,
    Up = 64,
    Right = 128,
    Down = 256,
    Minus = 512,
}

public enum ClickSide { Right, Left }

/// <summary>
/// Zwift Click v2 without the Zwift unlock: handshake and button frames. Both pucks speak the same; the left one stops
/// sending presses about 48 s after it connects unless the Zwift app has unlocked it (a challenge only Zwift's server
/// can sign; pairing the puck in the Zwift app does it for about a day), until a RESET. Whether it has, its challenges
/// tell (<see cref="LeftUnlockCheck"/>).
/// </summary>
public static class ZwiftClick
{
    public static readonly Guid Service = Uuids.Short(0xFC82);
    public static readonly Guid ServiceAlt = new("00000001-19ca-4651-86e5-fa29dcdd09d1");
    public static readonly Guid Async = new("00000002-19ca-4651-86e5-fa29dcdd09d1");   // notify: button frames
    public static readonly Guid SyncRx = new("00000003-19ca-4651-86e5-fa29dcdd09d1");  // write without response
    public static readonly Guid SyncTx = new("00000004-19ca-4651-86e5-fa29dcdd09d1");  // indicate: replies

    /// <summary>
    /// "RideOn" followed by 02 04, the handshake the official app writes (seen in an HCI capture). The pucks indicate back
    /// "RideOn 02 03": that last byte is their own state, not an echo of ours.
    /// </summary>
    public static readonly byte[] Handshake = [0x52, 0x69, 0x64, 0x65, 0x4F, 0x6E, 0x02, 0x04];

    /// <summary>The init GET the official app writes once shortly after the handshake (00 08 80 08).</summary>
    public static readonly byte[] InitGet = [0x00, 0x08, 0x80, 0x08];

    /// <summary>The init GET to send after the handshake: <see cref="InitGet"/> when switched on, null when off.</summary>
    public static byte[]? InitGetFor(bool enabled) => enabled ? InitGet : null;

    public const byte OpControllerNotification = 0x23;
    public const byte OpBattery = 0x19;
    public const byte OpEmpty = 0x15;
    public const byte OpVendor = 0xFF;
    public const byte OpReset = 0x18;
    /// <summary>Device information the pucks send by themselves (after the handshake; the left one its battery voltage as text every 5 s).</summary>
    public const byte OpDeviceInfo = 0x2A;

    // Button bits are 0 while pressed. Two published tables disagree for Z and "+", so both bits are accepted.
    const uint BitA = 0x10, BitB = 0x20, BitY = 0x40, BitZ = 0x80 | 0x100, BitPlus = 0x1000 | 0x2000;
    // The left puck (checked on hardware by others): the arrows, and "−" as 0x100 or 0x200 (the tables disagree again).
    // Read with its own mask: the right's Z mask would take its "−" for Z.
    const uint BitLeft = 0x1, BitUp = 0x2, BitRight = 0x4, BitDown = 0x8, BitMinus = 0x100 | 0x200;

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

    /// <summary>The pressed buttons of one puck.</summary>
    public static ClickButtons Pressed(uint buttonMap, ClickSide side) => side == ClickSide.Left ? PressedLeft(buttonMap) : Pressed(buttonMap);

    public static ClickButtons PressedLeft(uint buttonMap)
    {
        uint down = ~buttonMap;
        var r = ClickButtons.None;
        if ((down & BitLeft) != 0) r |= ClickButtons.Left;
        if ((down & BitUp) != 0) r |= ClickButtons.Up;
        if ((down & BitRight) != 0) r |= ClickButtons.Right;
        if ((down & BitDown) != 0) r |= ClickButtons.Down;
        if ((down & BitMinus) != 0) r |= ClickButtons.Minus;
        return r;
    }

    /// <summary>
    /// A status frame (vendor message 05: <c>FF 05 00</c> and a protobuf with field 93 or 95 holding the puck's MAC as
    /// text in field 1 and a mode in field 2): the field and the mode, or null. Field 95 comes about 2 s after every
    /// connection from both pucks; field 93 with mode 1 is the left puck's lock.
    /// </summary>
    public static (int Field, int Mode)? Status(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 4 || frame[0] != OpVendor || frame[1] != 0x05) return null;
        var msg = frame[3..];
        foreach (int field in new[] { 93, 95 })
            if (Protobuf.Bytes(msg, field) is { } inner) return (field, (int)(Protobuf.Varint(inner, 2) ?? 0));
        return null;
    }

    /// <summary>
    /// The left puck stopped sending presses: only a RESET (0x18) brings them back. Firmware 1.2.0 (others' reports);
    /// 1.0.1 sends no such frame, its presses just stop (see <see cref="LeftUnlockCheck"/>).
    /// </summary>
    public static bool IsLock(ReadOnlySpan<byte> frame) => Status(frame) is (93, 1);

    /// <summary>
    /// The unlock challenge (<c>FF 03 00</c>, a key and a nonce) the left puck sends a few seconds after connecting: the
    /// Zwift app has Zwift's server sign it and writes the answer back (<c>FF 04 00</c>).
    /// </summary>
    public static bool IsChallenge(ReadOnlySpan<byte> frame) => frame.Length >= 3 && frame[0] == OpVendor && frame[1] == 0x03;

    /// <summary>A frame in words, for the test log.</summary>
    public static string Describe(ReadOnlySpan<byte> frame, ClickSide side = ClickSide.Right)
    {
        if (ButtonMap(frame) is { } map) return $"buttons 0x{map:X8} [{Pressed(map, side)}]";
        if (Battery(frame) is { } pct) return $"battery {pct} %";
        if (IsHandshakeReply(frame)) return "handshake reply";
        if (Status(frame) is { } st) return $"status field {st.Field} mode {st.Mode}{(st is (93, 1) ? ": LOCKED" : "")}";
        if (IsChallenge(frame)) return "unlock challenge";
        if (frame.Length > 0 && frame[0] == OpDeviceInfo) return "device info";
        if (frame.Length > 0 && frame[0] == OpEmpty) return "empty";
        return "?";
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
    /// <summary>The first length-delimited field (a nested message, bytes or text) with this number, or null.</summary>
    public static byte[]? Bytes(ReadOnlySpan<byte> msg, int field)
    {
        int p = 0;
        while (p < msg.Length)
        {
            if (!ReadVarint(msg, ref p, out var key)) return null;
            int f = (int)(key >> 3), wire = (int)(key & 7);
            switch (wire)
            {
                case 0: if (!ReadVarint(msg, ref p, out _)) return null; break;
                case 1: if (!Skip(msg, ref p, 8)) return null; break;
                case 2:
                    if (!ReadVarint(msg, ref p, out var len) || len > (ulong)(msg.Length - p)) return null;
                    if (f == field) return msg.Slice(p, (int)len).ToArray();
                    p += (int)len;
                    break;
                case 5: if (!Skip(msg, ref p, 4)) return null; break;
                default: return null;
            }
        }
        return null;
    }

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
                case 1: if (!Skip(msg, ref p, 8)) return null; break;
                case 2:
                    if (!ReadVarint(msg, ref p, out var len) || len > (ulong)(msg.Length - p)) return null;
                    p += (int)len;
                    break;
                case 5: if (!Skip(msg, ref p, 4)) return null; break;
                default: return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Steps over a field of <paramref name="n"/> bytes; false when the message ends first. Every length is checked
    /// against what is left: a garbled frame with a length of 2^31 or more once moved the position backwards (review
    /// 2026-12-04: an endless loop on the Bluetooth thread, or an exception out of the frame handler).
    /// </summary>
    static bool Skip(ReadOnlySpan<byte> b, ref int p, int n)
    {
        if (b.Length - p < n) return false;
        p += n;
        return true;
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
