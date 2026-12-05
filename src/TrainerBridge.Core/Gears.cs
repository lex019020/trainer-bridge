namespace TrainerBridge.Core;

/// <summary>The gear tables to choose from (setting <see cref="BridgeConfig.Gears"/>).</summary>
public enum GearPreset
{
    /// <summary>Zwift's 24 virtual gears, 0.75–5.49 (the table before 2026-12).</summary>
    Zwift,
    /// <summary>24 gears 0.50–3.50, equal steps of 8.8 %: easier climbing gears, no gears for 50 km/h and more.</summary>
    Climbing,
    /// <summary>30 gears 0.50–3.50, equal steps of 6.9 %.</summary>
    Fine,
    /// <summary>GearEasiest to GearHardest in GearCount equal steps.</summary>
    Custom,
}

/// <summary>The gears in FLAT (setting <see cref="BridgeConfig.FlatGears"/>): a flat road needs no climbing gears.</summary>
public enum FlatGearPreset
{
    /// <summary>30 gears 1.60–5.00, equal steps of 4 % (about +10 % power): about 45 W to 1000 W (a sprint) at 90 rpm.</summary>
    FlatRoad,
    /// <summary>The same table as SIM (<see cref="BridgeConfig.Gears"/>).</summary>
    Same,
    /// <summary>FlatGearEasiest to FlatGearHardest in FlatGearCount equal steps.</summary>
    Custom,
}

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

    /// <summary>Where the bridge starts without a start gear set: the flat cruising gear (the Zwift table's 12).</summary>
    public const double StartRatio = 2.40;

    public const double MinRatio = 0.25, MaxRatio = 8, MinCount = 2, MaxCount = 60;

    /// <summary><paramref name="count"/> ratios from <paramref name="easiest"/> to <paramref name="hardest"/>, each step the same factor.</summary>
    public static double[] Even(double easiest, double hardest, int count)
    {
        count = (int)Math.Clamp(count, MinCount, MaxCount);
        easiest = Math.Clamp(easiest, MinRatio, MaxRatio / 1.2);
        hardest = Math.Clamp(hardest, easiest * 1.2, MaxRatio);
        return [.. Enumerable.Range(0, count).Select(i => Math.Round(easiest * Math.Pow(hardest / easiest, i / (double)(count - 1)), 3))];
    }

    public static double[] For(GearPreset preset, double easiest, double hardest, int count) => preset switch
    {
        GearPreset.Climbing => Even(0.50, 3.50, 24),
        GearPreset.Fine => Even(0.50, 3.50, 30),
        GearPreset.Custom => Even(easiest, hardest, count),
        _ => Default,
    };

    /// <summary>The flat road's gears: 30 from 1.60 to 5.00, about 45 W to a 1000 W sprint at 90 rpm, each step about +10 % power.</summary>
    public static readonly double[] FlatRoad = Even(1.60, 5.00, 30);

    public static double[] ForFlat(FlatGearPreset preset, double[] sim, double easiest, double hardest, int count) => preset switch
    {
        FlatGearPreset.Same => sim,
        FlatGearPreset.Custom => Even(easiest, hardest, count),
        _ => FlatRoad,
    };

    /// <summary>How many gears give steps of about <paramref name="stepPercent"/> % between the two ratios.</summary>
    public static int CountFor(double easiest, double hardest, double stepPercent) =>
        (int)Math.Clamp(Math.Round(Math.Log(hardest / easiest) / Math.Log(1 + stepPercent / 100)) + 1, MinCount, MaxCount);

    /// <summary>The average step of a table, percent.</summary>
    public static double StepPercent(IReadOnlyList<double> ratios) =>
        ratios.Count < 2 ? 0 : 100 * (Math.Pow(ratios[^1] / ratios[0], 1.0 / (ratios.Count - 1)) - 1);

    /// <summary>The 1-based gear whose ratio is nearest (in steps: on a log scale).</summary>
    public static int Nearest(IReadOnlyList<double> ratios, double ratio)
    {
        if (ratios.Count == 0 || ratio <= 0) return 1;
        int best = 0;
        for (int i = 1; i < ratios.Count; i++)
            if (Math.Abs(Math.Log(ratios[i] / ratio)) < Math.Abs(Math.Log(ratios[best] / ratio))) best = i;
        return best + 1;
    }
}

/// <summary>What a gear table means on the bike, for the Gears window (with the rider's mass and the bridge's physics).</summary>
public static class GearInfo
{
    /// <summary>Cadence in a gear on a climb at a steady power.</summary>
    public static double ClimbRpm(double ratio, double gradePercent, double watts, double massKg, BridgeConfig cfg)
    {
        double lo = 0.05, hi = 30;
        for (int i = 0; i < 60; i++)
        {
            double v = (lo + hi) / 2;
            if (Physics.Power(v, gradePercent, massKg, cfg.Crr, cfg.CdA) > watts) hi = v; else lo = v;
        }
        return (lo + hi) / 2 / (ratio * cfg.WheelCircumferenceM) * 60;
    }

    public static double SpeedKmh(double ratio, double rpm, BridgeConfig cfg) => Physics.Speed(rpm, ratio, cfg.WheelCircumferenceM) * 3.6;

    /// <summary>On the flat at 90 rpm, from the gear nearest 28 km/h: the power change of one step up, percent.</summary>
    public static double FlatStepPercent(IReadOnlyList<double> ratios, double massKg, BridgeConfig cfg)
    {
        if (ratios.Count < 2) return 0;
        double cruise = 28 / 3.6 / (90 / 60.0 * cfg.WheelCircumferenceM);
        int i = Math.Min(GearTable.Nearest(ratios, cruise) - 1, ratios.Count - 2);
        double P(double r) => Physics.Power(Physics.Speed(90, r, cfg.WheelCircumferenceM), 0, massKg, cfg.Crr, cfg.CdA);
        return 100 * (P(ratios[i + 1]) / P(ratios[i]) - 1);
    }

    /// <summary>The ratio that needs <paramref name="watts"/> on a flat road at <paramref name="rpm"/>.</summary>
    public static double FlatRatioFor(double watts, double rpm, double massKg, BridgeConfig cfg)
    {
        double lo = 0.05, hi = 20;
        for (int i = 0; i < 60; i++)
        {
            double r = (lo + hi) / 2;
            if (Physics.Power(Physics.Speed(rpm, r, cfg.WheelCircumferenceM), 0, massKg, cfg.Crr, cfg.CdA) > watts) hi = r; else lo = r;
        }
        return (lo + hi) / 2;
    }

    /// <summary>
    /// One line for FLAT: the table, which gears ride 60 to 300 W at 90 rpm (the rest of a climbing table is no use on a
    /// flat road), the power of the hardest one (a sprint) and of one step.
    /// </summary>
    public static string DescribeFlat(IReadOnlyList<double> ratios, double massKg, BridgeConfig cfg)
    {
        if (ratios.Count == 0) return "";
        int from = GearTable.Nearest(ratios, FlatRatioFor(60, 90, massKg, cfg));
        int to = GearTable.Nearest(ratios, FlatRatioFor(300, 90, massKg, cfg));
        double top = Physics.Power(Physics.Speed(90, ratios[^1], cfg.WheelCircumferenceM), 0, massKg, cfg.Crr, cfg.CdA);
        return $"{ratios.Count} gears {ratios[0]:0.00}–{ratios[^1]:0.00}, steps of {GearTable.StepPercent(ratios):0.#} %. " +
               $"At 90 rpm: gears {from}–{to} for 60–300 W, {top:0} W in gear {ratios.Count}; one step: {FlatStepPercent(ratios, massKg, cfg):+0;-0} % power.";
    }

    /// <summary>One line: the table and what it gives on a 12 % climb, at the top and per step.</summary>
    public static string Describe(IReadOnlyList<double> ratios, double massKg, BridgeConfig cfg) =>
        ratios.Count == 0 ? "" :
        $"{ratios.Count} gears {ratios[0]:0.00}–{ratios[^1]:0.00}, steps of {GearTable.StepPercent(ratios):0.#} %. " +
        $"A 12 % climb at 150 W: {ClimbRpm(ratios[0], 12, 150, massKg, cfg):0} rpm in gear 1; " +
        $"fastest at 95 rpm: {SpeedKmh(ratios[^1], 95, cfg):0} km/h; " +
        $"one step on the flat: {FlatStepPercent(ratios, massKg, cfg):+0;-0} % power.";
}

/// <summary>
/// The ratio the bike rides at while a shift settles (<see cref="BridgeConfig.ShiftSmoothingS"/>): it moves to the
/// gear's ratio as a real bike's speed would (exponentially, on a log scale), so the resistance changes over a second
/// or two instead of at once.
/// </summary>
public sealed class ShiftSmoother
{
    public double Now { get; private set; }

    public double Advance(double target, double dtSeconds, double tauSeconds)
    {
        if (tauSeconds <= 0 || Now <= 0 || target <= 0) return Now = target;
        double a = 1 - Math.Exp(-Math.Max(0, dtSeconds) / tauSeconds);
        Now = Math.Exp(Math.Log(Now) + Math.Log(target / Now) * a);
        if (Math.Abs(Math.Log(target / Now)) < 0.003) Now = target;   // within 0.3 %: there
        return Now;
    }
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
    double[] _ratios;
    /// <summary>The ratio of the gear the rider last chose: another table goes to the gear nearest it, so going to a table and back lands where it was.</summary>
    double _chosen;
    public GearBox(double[] ratios, int start) { _ratios = ratios; Gear = Math.Clamp(start, 1, ratios.Length); _chosen = Ratio; }

    public int Gear { get; private set; }
    /// <summary>The ratio of the gear the rider last chose (in another table than today's, maybe).</summary>
    public double Chosen => _chosen;
    public int Count => _ratios.Length;
    public double Ratio => _ratios[Gear - 1];
    public IReadOnlyList<double> Ratios => _ratios;

    /// <summary>This table is the one in use (the same array).</summary>
    public bool Uses(double[] ratios) => ReferenceEquals(_ratios, ratios);

    /// <summary>Another table: the gear becomes the one nearest the ratio of the gear last chosen.</summary>
    public void Replace(double[] ratios)
    {
        if (ratios.Length == 0) return;
        _ratios = ratios;
        Gear = GearTable.Nearest(ratios, _chosen);
    }

    public bool Up() { if (Gear >= _ratios.Length) return false; Gear++; _chosen = Ratio; return true; }
    public bool Down() { if (Gear <= 1) return false; Gear--; _chosen = Ratio; return true; }
    public void Set(int gear) { Gear = Math.Clamp(gear, 1, _ratios.Length); _chosen = Ratio; }
    /// <summary>
    /// The gear nearest this ratio, which stays the one chosen: a FLAT gear restored while the SIM table is in use (at
    /// start, or a rider read in the pause menu) is FLAT's again once that table comes back. Before, it was snapped to
    /// the SIM table for good: FLAT 27 (4.44) came back as about FLAT 21 (review 2026-12-04).
    /// </summary>
    public void SetRatio(double ratio)
    {
        if (ratio <= 0) return;
        _chosen = ratio;
        Gear = GearTable.Nearest(_ratios, ratio);
    }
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
        return Physics.Power(v, sim.GradePercent * _cfg.GradeScale, _cfg.MassKg, crr, _cfg.CdA, sim.WindMps);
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
        return k * (cfg.MassKg * Physics.G * (crr * Math.Cos(theta) + Math.Sin(theta)) + cw * air * Math.Abs(air));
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
