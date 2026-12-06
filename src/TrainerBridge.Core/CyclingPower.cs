using System.Buffers.Binary;

namespace TrainerBridge.Core;

/// <summary>Cycling Power Measurement (0x2A63): instantaneous power and crank revolution data.</summary>
public readonly record struct CyclingPowerMeasurement(int PowerW, ushort? CrankRevs, ushort? CrankEventTime)
{
    public static CyclingPowerMeasurement? Parse(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4) return null;
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(b);
        int power = BinaryPrimitives.ReadInt16LittleEndian(b[2..]);
        int p = 4;
        if ((flags & 0x01) != 0) p += 1; // pedal power balance
        if ((flags & 0x04) != 0) p += 2; // accumulated torque
        if ((flags & 0x10) != 0) p += 6; // wheel revolution data
        ushort? revs = null, time = null;
        if ((flags & 0x20) != 0 && p + 4 <= b.Length)
        {
            revs = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
            time = BinaryPrimitives.ReadUInt16LittleEndian(b[(p + 2)..]);
        }
        return new CyclingPowerMeasurement(power, revs, time);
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

/// <summary>
/// How much more the trainer reads than the power meter, learned while both read (in any ride mode), for ERG with the
/// meter's power sent to MyWhoosh: the trainer holds its target times this ratio of its own watts, so that the meter,
/// and MyWhoosh, read the target. A single-sided crank doubles one leg, so a rider's imbalance moves its figure by
/// several per cent (2026-12-06: own ERG 150 W held by the trainer, 135 W on the crank and in MyWhoosh). Both sensors
/// read the same pedalling whatever the target is, so the ratio does not chase the targets it scales.
/// </summary>
public sealed class PowerMatch
{
    public const double MinRatio = 0.8, MaxRatio = 1.25;
    /// <summary>The learning's memory: the last minute or so counts.</summary>
    public const double TauSeconds = 60;
    /// <summary>Riding with both read before the ratio is used (1 until then).</summary>
    public const double MinSeconds = 15;
    /// <summary>Below this either figure is a coast or a stop, not a measurement worth comparing.</summary>
    public const int MinW = 50;

    double _trainer, _meter, _seconds;

    /// <summary>A step of <paramref name="dt"/> seconds with the trainer's and the meter's power.</summary>
    public void Add(double dt, int trainerW, int meterW)
    {
        if (dt <= 0 || dt > 2 || trainerW < MinW || meterW < MinW) return;
        double keep = Math.Exp(-dt / TauSeconds);
        _trainer = _trainer * keep + trainerW * dt;
        _meter = _meter * keep + meterW * dt;
        _seconds += dt;
    }

    public void Clear() => _trainer = _meter = _seconds = 0;

    /// <summary>Whether the ratio has been learned (else <see cref="Ratio"/> is 1).</summary>
    public bool Learned => _seconds >= MinSeconds && _meter > 0;

    /// <summary>The trainer's watts over the meter's, to 0.01 (so that a target changes only when it moves by 1 %).</summary>
    public double Ratio => Learned ? Math.Clamp(Math.Round(_trainer / _meter, 2), MinRatio, MaxRatio) : 1;

    /// <summary>The trainer's target for a target the meter should read.</summary>
    public int Scale(int targetW) => (int)Math.Round(targetW * Ratio);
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
