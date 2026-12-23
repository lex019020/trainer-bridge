using System.Buffers.Binary;

namespace TrainerBridge.Core;

/// <summary>Cycling Power Measurement (0x2A63): instantaneous power, the legs' balance and crank revolution data.</summary>
/// <param name="BalancePercent">One pedal's share of the power (a dual-sided meter); null when the meter sends none.</param>
/// <param name="BalanceIsLeft">The meter says that share is the left pedal's (its flag says "left" or "unknown").</param>
public readonly record struct CyclingPowerMeasurement(int PowerW, ushort? CrankRevs, ushort? CrankEventTime,
    double? BalancePercent = null, bool BalanceIsLeft = false)
{
    /// <summary>The left pedal's own watts by the balance (taken as the left one's when the meter does not say whose it is).</summary>
    public double? LeftW => PowerW * BalancePercent / 100;

    public static CyclingPowerMeasurement? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4) return null;
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(b);
        int power = BinaryPrimitives.ReadInt16LittleEndian(b[2..]);
        int p = 4;
        double? balance = null;
        if ((flags & 0x01) != 0)   // pedal power balance, in half percents
        {
            if (p < b.Length) balance = b[p] / 2.0;
            p += 1;
        }
        if ((flags & 0x04) != 0) p += 2; // accumulated torque
        if ((flags & 0x10) != 0) p += 6; // wheel revolution data
        ushort? revs = null, time = null;
        if ((flags & 0x20) != 0 && p + 4 <= b.Length)
        {
            revs = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
            time = BinaryPrimitives.ReadUInt16LittleEndian(b[(p + 2)..]);
        }
        return new CyclingPowerMeasurement(power, revs, time, balance, balance is not null && (flags & 0x02) != 0);
    }

    /// <summary>Power with crank revolution data (flags bit 5), as the bridge sends it to MyWhoosh.</summary>
    public static byte[] Encode(int powerW, ushort crankRevs, ushort crankEventTime1024)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(b, 0x0020);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(2), (short)Math.Clamp(powerW, 0, short.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), crankRevs);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(6), crankEventTime1024);
        return b;
    }
}

/// <summary>
/// A power meter's readings averaged over the last few seconds, each one counted for as long as it stood (until the
/// next one): a single-sided crank's figure swings by 10-20 W from one pedal stroke to the next, which MyWhoosh shows
/// as it comes when the bridge passes it on.
/// </summary>
public sealed class PowerAverage
{
    /// <summary>The longest window asked for; older readings are dropped.</summary>
    public const double MaxSeconds = 10;

    readonly Queue<(DateTime At, int W)> _readings = new();
    readonly object _gate = new();

    public void Add(int w, DateTime now)
    {
        lock (_gate)
        {
            _readings.Enqueue((now, w));
            // (one reading older than the window stays: it stood until the next one, inside the window)
            while (_readings.Count > 1 && (now - _readings.ElementAt(1).At).TotalSeconds > MaxSeconds) _readings.Dequeue();
        }
    }

    public void Clear()
    {
        lock (_gate) _readings.Clear();
    }

    /// <summary>The mean over the last <paramref name="seconds"/> (the last reading for 0); null before the first one.</summary>
    public int? Over(double seconds, DateTime now)
    {
        lock (_gate)
        {
            if (_readings.Count == 0) return null;
            var all = _readings.ToArray();
            if (seconds <= 0) return all[^1].W;
            var from = now.AddSeconds(-Math.Min(seconds, MaxSeconds));
            double sum = 0, total = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var start = all[i].At < from ? from : all[i].At;
                var end = i + 1 < all.Length ? all[i + 1].At : now;
                double s = (end - start).TotalSeconds;
                if (s <= 0) continue;
                sum += all[i].W * s;
                total += s;
            }
            return total > 0 ? (int)Math.Round(sum / total) : all[^1].W;
        }
    }
}

/// <summary>CSC Measurement (0x2A5B) of a speed and cadence sensor: its crank revolution data, when it has any.</summary>
public readonly record struct CscMeasurement(ushort? CrankRevs, ushort? CrankEventTime)
{
    public static CscMeasurement? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 1) return null;
        int flags = b[0], p = 1;
        if ((flags & 0x01) != 0) p += 6;   // wheel revolution data: 32-bit revolutions, 16-bit event time
        if ((flags & 0x02) == 0 || p + 4 > b.Length) return new CscMeasurement(null, null);
        return new CscMeasurement(BinaryPrimitives.ReadUInt16LittleEndian(b[p..]), BinaryPrimitives.ReadUInt16LittleEndian(b[(p + 2)..]));
    }
}

/// <summary>
/// Cadence from successive crank revolution counters (1/1024 s event times, both wrap at 16 bits). Two samples far
/// apart say nothing: the event time wraps every 64 s, and a meter that rebooted counts from 0 again. Before, a meter
/// back after 70 s gave about 1000 rpm, and one that rebooted about 100 000 (review 2026-12-04).
/// </summary>
public sealed class CrankCadence
{
    /// <summary>Above this a sample is a counter that jumped, not a rider.</summary>
    public const double MaxRpm = 250;
    /// <summary>Samples further apart than this are not compared.</summary>
    static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);

    ushort? _revs, _time;
    DateTime _lastFeed = DateTime.MinValue, _lastChange = DateTime.MinValue;

    public double? Rpm { get; private set; }

    public void Feed(ushort revs, ushort time, DateTime now)
    {
        if (_revs is { } r0 && _time is { } t0 && now - _lastFeed <= MaxGap)
        {
            int dr = (ushort)(revs - r0);
            int dt = (ushort)(time - t0);
            double rpm = dt > 0 ? dr * 60.0 * 1024 / dt : 0;
            if (dr > 0 && dt > 0 && rpm <= MaxRpm)
            {
                Rpm = rpm;
                _lastChange = now;
            }
            else if ((now - _lastChange).TotalSeconds > 3) Rpm = 0;
        }
        else if ((now - _lastChange).TotalSeconds > 3) Rpm = 0;
        _revs = revs;
        _time = time;
        _lastFeed = now;
    }

    /// <summary>The meter went away: its next counters are not compared with the old ones.</summary>
    public void Reset()
    {
        _revs = _time = null;
        Rpm = null;
    }
}

/// <summary>Synthesizes crank revolution counters from a cadence, for the Cycling Power data the bridge serves.</summary>
public sealed class CrankSynth
{
    double _revs;
    double _eventTime; // seconds of the last whole revolution
    double _now;

    public ushort Revs => (ushort)((long)_revs & 0xFFFF);
    public ushort EventTime1024 => (ushort)((long)(_eventTime * 1024) & 0xFFFF);

    public void Advance(double cadenceRpm, double dtSeconds)
    {
        _now += dtSeconds;
        if (cadenceRpm <= 0) return;
        double before = Math.Floor(_revs);
        _revs += cadenceRpm / 60.0 * dtSeconds;
        double after = Math.Floor(_revs);
        if (after > before)
        {
            // time of the latest whole revolution inside this step
            double frac = (_revs - after) / (cadenceRpm / 60.0);
            _eventTime = _now - frac;
        }
    }
}
