namespace TrainerBridge.Core;

public static class GearTable
{
    /// <summary>
    /// 24 virtual gears, wheel revolutions per crank revolution, from about 34x45 (0.75) to 53x10 (5.5),
    /// steps of about 8-10 %, like Zwift's virtual shifting.
    /// </summary>
    public static readonly double[] Default =
    [
        0.75, 0.87, 0.99, 1.11, 1.23, 1.38, 1.53, 1.68, 1.86, 2.04, 2.22, 2.40,
        2.61, 2.82, 3.03, 3.24, 3.49, 3.74, 3.99, 4.24, 4.54, 4.84, 5.14, 5.49,
    ];
}

/// <summary>Road-bike physics: power needed to hold a speed.</summary>
public static class Physics
{
    public const double G = 9.80665;
    public const double AirDensity = 1.225;

    /// <summary>Virtual speed in m/s for a cadence and gear ratio.</summary>
    public static double Speed(double cadenceRpm, double gearRatio, double wheelCircumferenceM) =>
        Math.Max(0, cadenceRpm) / 60.0 * gearRatio * wheelCircumferenceM;

    /// <summary>
    /// P = (m g (crr cos t + sin t) + 0.5 rho CdA (v + w)^2) v, with t = atan(grade / 100).
    /// Wind is the headwind component in m/s (FTMS sends positive for headwind).
    /// </summary>
    public static double Power(double speedMps, double gradePercent, double massKg, double crr, double cda, double windMps = 0)
    {
        double theta = Math.Atan(gradePercent / 100.0);
        double rolling = massKg * G * crr * Math.Cos(theta);
        double gravity = massKg * G * Math.Sin(theta);
        double air = speedMps + windMps;
        double aero = 0.5 * AirDensity * cda * air * Math.Abs(air);
        return (rolling + gravity + aero) * speedMps;
    }
}

/// <summary>Current virtual gear, 1-based.</summary>
public sealed class GearBox
{
    readonly double[] _ratios;
    public GearBox(double[] ratios, int start) { _ratios = ratios; Gear = Math.Clamp(start, 1, ratios.Length); }

    public int Gear { get; private set; }
    public int Count => _ratios.Length;
    public double Ratio => _ratios[Gear - 1];

    public bool Up() { if (Gear >= _ratios.Length) return false; Gear++; return true; }
    public bool Down() { if (Gear <= 1) return false; Gear--; return true; }
    public void Set(int gear) => Gear = Math.Clamp(gear, 1, _ratios.Length);
}

/// <summary>
/// Turns MyWhoosh's simulation, the rider's cadence and the virtual gear into a target power for the trainer.
/// Cadence is smoothed exponentially; the output changes no faster than <see cref="BridgeConfig.MaxPowerRateWps"/>,
/// except right after a gear change, which should be felt at once.
/// </summary>
public sealed class GearPowerModel
{
    readonly BridgeConfig _cfg;
    double? _cadence;
    double? _output;
    bool _boost;

    public GearPowerModel(BridgeConfig cfg) { _cfg = cfg; }

    public double SmoothedCadence => _cadence ?? 0;
    public double LastSpeedMps { get; private set; }
    public double LastRawPowerW { get; private set; }

    /// <summary>Lets the next update jump straight to the new value (after a gear change).</summary>
    public void OnGearChanged() => _boost = true;

    public void Reset() { _cadence = null; _output = null; }

    /// <summary>Raw (unsmoothed) target for a cadence, gear ratio and simulation.</summary>
    public double RawPower(double cadenceRpm, double gearRatio, SimParams sim)
    {
        double v = Physics.Speed(cadenceRpm, gearRatio, _cfg.WheelCircumferenceM);
        double crr = sim.Crr > 0 ? sim.Crr : _cfg.Crr;
        return Physics.Power(v, sim.GradePercent * _cfg.GradeScale, _cfg.RiderMassKg, crr, _cfg.CdA, sim.WindMps);
    }

    /// <summary>Feeds a cadence sample taken <paramref name="dtSeconds"/> after the previous one; returns the clamped target in W.</summary>
    public int Update(double cadenceRpm, double gearRatio, SimParams sim, double dtSeconds)
    {
        dtSeconds = Math.Clamp(dtSeconds, 0.01, 2);
        double alpha = 1 - Math.Pow(1 - _cfg.CadenceSmoothing, dtSeconds);
        _cadence = _cadence is null ? cadenceRpm : _cadence + alpha * (cadenceRpm - _cadence.Value);

        LastSpeedMps = Physics.Speed(_cadence.Value, gearRatio, _cfg.WheelCircumferenceM);
        double raw = RawPower(_cadence.Value, gearRatio, sim);
        LastRawPowerW = raw;
        double target = Math.Clamp(raw, _cfg.MinPowerW, _cfg.MaxPowerW);

        if (_output is null || _boost) _output = target;
        else
        {
            double maxStep = _cfg.MaxPowerRateWps * dtSeconds;
            _output += Math.Clamp(target - _output.Value, -maxStep, maxStep);
        }
        _boost = false;
        return (int)Math.Round(_output.Value);
    }
}

/// <summary>
/// Virtual gears done by the trainer's own simulation. With the same cadence the virtual bike goes k times as fast as
/// the trainer's wheel (k = virtual ratio / trainer ratio). The trainer's force at its wheel speed v must then be
/// k * F_virtual(k v): the speed-independent part (rolling + gravity) scales by k, the air part by k^3 and the wind by 1/k.
/// The trainer applies that physics itself, so resistance reacts to cadence at once, like on the road.
/// </summary>
public static class TrainerSimGears
{
    public const double MaxCw = 2.55;     // FTMS: uint8, 0.01 kg/m
    public const double MaxCrr = 0.0255;  // FTMS: uint8, 0.0001

    public static SimParams For(SimParams app, double virtualRatio, BridgeConfig cfg)
    {
        double k = virtualRatio / cfg.TrainerGearRatio;
        double crr = app.Crr > 0 ? app.Crr : cfg.Crr;
        double grade = app.GradePercent * cfg.GradeScale;
        double theta = Math.Atan(grade / 100);
        double cwVirtual = 0.5 * Physics.AirDensity * cfg.CdA;

        // Speed-independent force the trainer must produce, as a fraction of its own weight force.
        double share = k * cfg.RiderMassKg / cfg.TrainerSimMassKg * (crr * Math.Cos(theta) + Math.Sin(theta));
        double sinT = Math.Clamp(share - crr, -0.5, 0.5); // trainer keeps the same crr; cos(theta') ~ 1
        double gradeT = Math.Tan(Math.Asin(sinT)) * 100;

        double cwT = Math.Min(cwVirtual * k * k * k, MaxCw);
        double windT = k > 0 ? app.WindMps / k : 0;
        return new SimParams(windT, Math.Round(Math.Clamp(gradeT, -20, 40), 2), Math.Min(crr, MaxCrr), Math.Round(cwT, 2));
    }
}
