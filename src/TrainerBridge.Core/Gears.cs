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
/// Virtual gears through the trainer's own simulation. With the same cadence the virtual bike goes k times as fast as
/// the trainer's wheel (k = virtual ratio / trainer ratio), so the trainer must produce F = k * F_virtual(k v) at its
/// wheel speed v. A live fit on the D500 (2026-11-14) showed it follows the grade well (as a mass of about 85 kg) but
/// applies only about a quarter of the wind-resistance coefficient, so the whole force, air included, is sent as a
/// grade for the current wheel speed; the bridge refreshes it as the speed changes and at once on a shift.
/// </summary>
public static class TrainerSimGears
{
    /// <summary>Wind-resistance coefficient sent to the trainer: nearly zero, the air is in the grade.</summary>
    public const double SentCw = 0.01;

    /// <summary>Force the trainer must produce at its wheel speed for the virtual bike, N.</summary>
    public static double TrainerForce(SimParams app, double virtualRatio, double trainerSpeedMps, BridgeConfig cfg)
    {
        double k = virtualRatio / cfg.TrainerGearRatio;
        double crr = app.Crr > 0 ? app.Crr : cfg.Crr;
        double theta = Math.Atan(app.GradePercent * cfg.GradeScale / 100);
        double cw = 0.5 * Physics.AirDensity * cfg.CdA;
        double air = k * Math.Max(0, trainerSpeedMps) + app.WindMps;
        return k * (cfg.RiderMassKg * Physics.G * (crr * Math.Cos(theta) + Math.Sin(theta)) + cw * air * Math.Abs(air));
    }

    public static SimParams For(SimParams app, double virtualRatio, double trainerSpeedMps, BridgeConfig cfg)
    {
        double crr = app.Crr > 0 ? app.Crr : cfg.Crr;
        double force = TrainerForce(app, virtualRatio, trainerSpeedMps, cfg);
        double cwPart = cfg.TrainerCwFactor * SentCw * trainerSpeedMps * trainerSpeedMps;
        double sinT = Math.Clamp((force - cwPart) / (cfg.TrainerSimMassKg * Physics.G) - crr, -0.3, 0.4);
        double grade = Math.Tan(Math.Asin(sinT)) * 100;
        return new SimParams(0, Math.Round(Math.Clamp(grade, -20, 40), 1), crr, SentCw);
    }
}
