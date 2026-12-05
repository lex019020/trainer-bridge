using System.Buffers.Binary;

namespace TrainerBridge.Core;

/// <summary>Bluetooth SIG UUIDs used by the bridge.</summary>
public static class Uuids
{
    public static Guid Short(ushort v) => new($"0000{v:x4}-0000-1000-8000-00805f9b34fb");

    /// <summary>16-bit value of a SIG base UUID, or null for a vendor UUID.</summary>
    public static ushort? ToShort(Guid g)
    {
        var s = g.ToString();
        return s.EndsWith("-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase) && s.StartsWith("0000")
            ? Convert.ToUInt16(s.Substring(4, 4), 16) : null;
    }

    public static readonly Guid FtmsService = Short(0x1826);
    public static readonly Guid FtmsFeature = Short(0x2ACC);
    public static readonly Guid IndoorBikeData = Short(0x2AD2);
    public static readonly Guid TrainingStatus = Short(0x2AD3);
    public static readonly Guid SupportedResistanceRange = Short(0x2AD6);
    public static readonly Guid SupportedPowerRange = Short(0x2AD8);
    public static readonly Guid FtmsControlPoint = Short(0x2AD9);
    public static readonly Guid FitnessMachineStatus = Short(0x2ADA);

    public static readonly Guid CyclingPowerService = Short(0x1818);
    public static readonly Guid CyclingPowerMeasurement = Short(0x2A63);
    public static readonly Guid CyclingPowerFeature = Short(0x2A65);
    public static readonly Guid SensorLocation = Short(0x2A5D);

    public static readonly Guid CscService = Short(0x1816);
    public static readonly Guid CscMeasurement = Short(0x2A5B);
}

/// <summary>FTMS Control Point opcodes (FTMS spec 4.16).</summary>
public enum FtmsOp : byte
{
    RequestControl = 0x00,
    Reset = 0x01,
    SetTargetSpeed = 0x02,
    SetTargetInclination = 0x03,
    SetTargetResistance = 0x04,
    SetTargetPower = 0x05,
    SetTargetHeartRate = 0x06,
    StartOrResume = 0x07,
    StopOrPause = 0x08,
    SetIndoorBikeSimulation = 0x11,
    SetWheelCircumference = 0x12,
    SpinDownControl = 0x13,
    SetTargetedCadence = 0x14,
    ResponseCode = 0x80,
}

public enum FtmsResult : byte
{
    Success = 0x01,
    OpCodeNotSupported = 0x02,
    InvalidParameter = 0x03,
    OperationFailed = 0x04,
    ControlNotPermitted = 0x05,
}

/// <summary>Indoor Bike Simulation parameters as FTMS carries them.</summary>
public readonly record struct SimParams(double WindMps, double GradePercent, double Crr, double CwKgPerM)
{
    public static readonly SimParams Flat = new(0, 0, 0.004, 0.51);

    /// <summary>Payload after the opcode: wind sint16 0.001 m/s, grade sint16 0.01 %, crr uint8 0.0001, cw uint8 0.01 kg/m.</summary>
    public static SimParams Parse(ReadOnlySpan<byte> p)
    {
        double wind = p.Length >= 2 ? BinaryPrimitives.ReadInt16LittleEndian(p) / 1000.0 : 0;
        double grade = p.Length >= 4 ? BinaryPrimitives.ReadInt16LittleEndian(p[2..]) / 100.0 : 0;
        double crr = p.Length >= 5 ? p[4] / 10000.0 : 0.004;
        double cw = p.Length >= 6 ? p[5] / 100.0 : 0.51;
        return new SimParams(wind, grade, crr, cw);
    }

    public byte[] Encode()
    {
        var b = new byte[7];
        b[0] = (byte)FtmsOp.SetIndoorBikeSimulation;
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(1), ClampShort(WindMps * 1000));
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(3), ClampShort(GradePercent * 100));
        b[5] = (byte)Math.Clamp(Math.Round(Crr * 10000), 0, 255);
        b[6] = (byte)Math.Clamp(Math.Round(CwKgPerM * 100), 0, 255);
        return b;
    }

    public override string ToString() => $"grade {GradePercent:0.00} % wind {WindMps:0.000} m/s crr {Crr:0.0000} cw {CwKgPerM:0.00}";

    static short ClampShort(double v) => (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
}

/// <summary>The parts of Indoor Bike Data the bridge uses.</summary>
public sealed record IndoorBikeData(double? SpeedKmh, double? CadenceRpm, int? PowerW, int? HeartRate)
{
    /// <summary>Parses FTMS 2AD2 (flags uint16 then optional fields in spec order).</summary>
    public static IndoorBikeData? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 2) return null;
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(b);
        int p = 2;
        double? speed = null, cadence = null; int? power = null, hr = null;
        int len = b.Length;
        bool Need(int n) => p + n <= len;
        if ((flags & 0x0001) == 0) { if (!Need(2)) return null; speed = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]) / 100.0; p += 2; }
        if ((flags & 0x0002) != 0) p += 2; // average speed
        if ((flags & 0x0004) != 0) { if (!Need(2)) return null; cadence = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]) / 2.0; p += 2; }
        if ((flags & 0x0008) != 0) p += 2; // average cadence
        if ((flags & 0x0010) != 0) p += 3; // total distance
        if ((flags & 0x0020) != 0) p += 2; // resistance level
        if ((flags & 0x0040) != 0) { if (!Need(2)) return null; power = BinaryPrimitives.ReadInt16LittleEndian(b[p..]); p += 2; }
        if ((flags & 0x0080) != 0) p += 2; // average power
        if ((flags & 0x0100) != 0) p += 5; // expended energy
        if ((flags & 0x0200) != 0) { if (!Need(1)) return new(speed, cadence, power, hr); hr = b[p]; p += 1; }
        return new IndoorBikeData(speed, cadence, power, hr);
    }

    /// <summary>Encodes speed, cadence, power (and heart rate when known).</summary>
    public byte[] Encode()
    {
        int flags = 0x0004 | 0x0040; // cadence + power; bit0 = 0 means instantaneous speed is present
        if (HeartRate is not null) flags |= 0x0200;
        var b = new List<byte>(12);
        b.Add((byte)flags); b.Add((byte)(flags >> 8));
        ushort speed = (ushort)Math.Clamp(Math.Round((SpeedKmh ?? 0) * 100), 0, ushort.MaxValue);
        ushort cad = (ushort)Math.Clamp(Math.Round((CadenceRpm ?? 0) * 2), 0, ushort.MaxValue);
        short pw = (short)Math.Clamp(PowerW ?? 0, short.MinValue, short.MaxValue);
        b.Add((byte)speed); b.Add((byte)(speed >> 8));
        b.Add((byte)cad); b.Add((byte)(cad >> 8));
        b.Add((byte)pw); b.Add((byte)(pw >> 8));
        if (HeartRate is { } h) b.Add((byte)Math.Clamp(h, 0, 255));
        return b.ToArray();
    }
}

/// <summary>Builders and decoders for Control Point and Machine Status messages.</summary>
public static class Ftms
{
    public static byte[] RequestControl() => [(byte)FtmsOp.RequestControl];
    public static byte[] Reset() => [(byte)FtmsOp.Reset];
    public static byte[] Start() => [(byte)FtmsOp.StartOrResume];

    public static byte[] SetTargetPower(int watts)
    {
        short w = (short)Math.Clamp(watts, 0, short.MaxValue);
        return [(byte)FtmsOp.SetTargetPower, (byte)w, (byte)(w >> 8)];
    }

    /// <summary>Resistance level in FTMS units of 0.1 (uint8).</summary>
    public static byte[] SetTargetResistance(double level) =>
        [(byte)FtmsOp.SetTargetResistance, (byte)Math.Clamp(Math.Round(level * 10), 0, 255)];

    public static byte[] Response(byte requestOp, FtmsResult result) => [(byte)FtmsOp.ResponseCode, requestOp, (byte)result];

    /// <summary>Fitness Machine Status: target power changed.</summary>
    public static byte[] StatusTargetPower(int watts) { short w = (short)watts; return [0x08, (byte)w, (byte)(w >> 8)]; }
    public static byte[] StatusSimulation(SimParams s) { var e = s.Encode(); e[0] = 0x12; return e; }
    public static byte[] StatusReset() => [0x01];
    public static byte[] StatusStarted() => [0x04];
    public static byte[] StatusStopped() => [0x02, 0x01];
    public static byte[] StatusTargetResistance(byte level) => [0x07, level];

    /// <summary>FTMS Feature: machine features uint32, target setting features uint32.</summary>
    public static byte[] Feature(uint machine, uint target)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(b, machine);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), target);
        return b;
    }

    /// <summary>Supported range: min, max as sint16, increment as uint16 (units of the characteristic).</summary>
    public static byte[] Range(short min, short max, ushort step)
    {
        var b = new byte[6];
        BinaryPrimitives.WriteInt16LittleEndian(b, min);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(2), max);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), step);
        return b;
    }

    public static string Describe(ReadOnlySpan<byte> cp)
    {
        if (cp.Length == 0) return "(empty)";
        var op = (FtmsOp)cp[0];
        var p = cp[1..];
        return op switch
        {
            FtmsOp.RequestControl => "RequestControl",
            FtmsOp.Reset => "Reset",
            FtmsOp.StartOrResume => "Start",
            FtmsOp.StopOrPause => $"Stop({(p.Length > 0 ? p[0] : 0)})",
            FtmsOp.SetTargetPower when p.Length >= 2 => $"SetTargetPower {BinaryPrimitives.ReadInt16LittleEndian(p)} W",
            FtmsOp.SetTargetResistance when p.Length >= 1 => $"SetTargetResistance {p[0] / 10.0}",
            FtmsOp.SetTargetInclination when p.Length >= 2 => $"SetTargetInclination {BinaryPrimitives.ReadInt16LittleEndian(p) / 10.0} %",
            FtmsOp.SetIndoorBikeSimulation => $"SetSimulation {SimParams.Parse(p)}",
            FtmsOp.SetWheelCircumference when p.Length >= 2 => $"SetWheelCircumference {BinaryPrimitives.ReadUInt16LittleEndian(p) / 10.0} mm",
            FtmsOp.SpinDownControl => "SpinDown",
            FtmsOp.ResponseCode when p.Length >= 2 => $"Response to {(FtmsOp)p[0]}: {(FtmsResult)p[1]}",
            _ => $"op 0x{cp[0]:X2} [{Log.Hex(cp)}]",
        };
    }

    public static string DescribeStatus(ReadOnlySpan<byte> b) => b.Length == 0 ? "(empty)" : b[0] switch
    {
        0x01 => "reset",
        0x02 => "stopped/paused",
        0x04 => "started",
        0x07 when b.Length >= 2 => $"target resistance -> {b[1] / 10.0}",
        0x08 when b.Length >= 3 => $"target power -> {BinaryPrimitives.ReadInt16LittleEndian(b[1..])} W",
        0x12 => $"simulation -> {SimParams.Parse(b[1..])}",
        0x14 => "spin down status",
        0xFF => "CONTROL PERMISSION LOST",
        _ => Log.Hex(b),
    };
}
