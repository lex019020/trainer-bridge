using System.Buffers.Binary;

namespace TrainerBridge.Core.DirCon;

public enum DirConMsg : byte
{
    DiscoverServices = 0x01,
    DiscoverCharacteristics = 0x02,
    Read = 0x03,
    Write = 0x04,
    EnableNotifications = 0x05,
    Notification = 0x06,
    Echo = 0x07,
}

public enum DirConRc : byte
{
    Success = 0,
    UnknownMessage = 1,
    UnexpectedError = 2,
    ServiceNotFound = 3,
    CharacteristicNotFound = 4,
    NotSupported = 5,
    WriteFailed = 6,
    UnknownProtocol = 7,
}

/// <summary>DirCon characteristic properties (its own bit values, not BLE's).</summary>
[Flags]
public enum DirConProps : byte { Read = 0x01, Write = 0x02, Notify = 0x04, Indicate = 0x08 }

/// <summary>
/// Wahoo DirCon frame: version (1), message id, sequence number, response code, payload length (uint16 big-endian), payload.
/// UUIDs in payloads are 16 bytes in canonical (big-endian) order.
/// </summary>
public sealed record DirConPacket(DirConMsg Id, byte Seq, DirConRc Rc, byte[] Payload)
{
    public const int HeaderSize = 6;
    public const byte Version = 1;

    /// <summary>
    /// Parses one frame from the start of <paramref name="buf"/>. Returns false when more bytes are needed.
    /// <paramref name="version"/> reports the frame's version byte so the caller can reject unknown versions.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> buf, out DirConPacket? packet, out int consumed, out byte version)
    {
        packet = null; consumed = 0; version = 0;
        if (PayloadLength(buf) is not { } len || buf.Length < HeaderSize + len) return false;
        version = buf[0];
        packet = new DirConPacket((DirConMsg)buf[1], buf[2], (DirConRc)buf[3], buf.Slice(HeaderSize, len).ToArray());
        consumed = HeaderSize + len;
        return true;
    }

    /// <summary>The payload length announced by the header at the start of <paramref name="buf"/>; null while the header is incomplete.</summary>
    public static int? PayloadLength(ReadOnlySpan<byte> buf) => buf.Length < HeaderSize ? null : BinaryPrimitives.ReadUInt16BigEndian(buf[4..]);

    public byte[] Encode()
    {
        var b = new byte[HeaderSize + Payload.Length];
        b[0] = Version;
        b[1] = (byte)Id;
        b[2] = Seq;
        b[3] = (byte)Rc;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), (ushort)Payload.Length);
        Payload.CopyTo(b, HeaderSize);
        return b;
    }

    public static byte[] Uuid(Guid g) => g.ToByteArray(bigEndian: true);
    public static Guid Uuid(ReadOnlySpan<byte> b) => new(b[..16], bigEndian: true);

    public static byte[] Concat(params byte[][] parts)
    {
        var r = new byte[parts.Sum(p => p.Length)];
        int o = 0;
        foreach (var p in parts) { p.CopyTo(r, o); o += p.Length; }
        return r;
    }
}
