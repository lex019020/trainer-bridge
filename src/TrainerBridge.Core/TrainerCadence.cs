namespace TrainerBridge.Core;

/// <summary>
/// The cadence to report from the trainer's own figures. While the rider pushes, the chain turns the trainer's cog, so
/// the flywheel's speed is the cadence times the bike's own gear: speed = cadence × k. The D500 gets its cadence wrong
/// when the resistance drops at once: at the end of an ERG interval (208 → 113 W, ride log 2026-12-02) it said
/// 104 → 187 rpm for 8 s while the speed fell from 33 to 30 km/h, then 0 rpm for 6 s while the rider still pushed
/// 146 W. So while the rider pushes, a cadence that does not fit the speed is replaced by the one the speed gives.
/// k is learnt while the trainer's cadence holds steady (2.51–2.56 wheel turns per crank turn on every ride since
/// 2026-11-25); until then the trainer's figure is passed on as it is.
/// When the rider stops pedalling under the trainer's brake the D500 goes on reporting 25–60 W from the flywheel alone
/// and repeats its last cadence (92 rpm for 10 s after a sprint, ride log 2026-12-05): power far below the trainer's
/// target while its speed falls is coasting, and the cadence is 0.
/// </summary>
public sealed class TrainerCadence
{
    /// <summary>The rider pushes (the drive is engaged): the speed gives the cadence.</summary>
    public const int PushW = 25;
    /// <summary>A cadence this far from the speed's (rpm, or this share of it, whichever is more) is replaced.</summary>
    const double OffRpm = 10, OffShare = 0.15;
    /// <summary>The trainer's figure holds within this (rpm) for <see cref="SteadyFor"/>: it is right, and k is learnt from it.</summary>
    const double SteadyRpm = 3;
    static readonly TimeSpan SteadyFor = TimeSpan.FromSeconds(3);
    /// <summary>A steady figure this far from k (share) is believed only after <see cref="NewGearFor"/>: the bike's gear changed.</summary>
    const double NewGearShare = 0.2;
    static readonly TimeSpan NewGearFor = TimeSpan.FromSeconds(15);
    /// <summary>The D500 sometimes reports 0 rpm for a few seconds while the flywheel still turns fast: the last figure holds.</summary>
    static readonly TimeSpan HoldZero = TimeSpan.FromSeconds(4);
    /// <summary>
    /// ...but only this long after the last push: its power reading drops to 0 for a second or two as well (at the end of
    /// an ERG interval, 64 → 0 → 38 W), while a rider who stops pedalling coasts with no power for longer and the cadence
    /// is 0 (the trainer's own figure goes to 0 about a second after the last push).
    /// </summary>
    static readonly TimeSpan HoldUnpushed = TimeSpan.FromSeconds(2.5);
    /// <summary>
    /// Power below this share of the power the trainer was told to hold is no push: ERG holds its target while the rider
    /// pedals, also as the cadence drops; under 25 W with no power target.
    /// </summary>
    const double LowShare = 0.6;
    /// <summary>
    /// Low power while the speed falls this long is coasting: a shorter dip is the end of an interval or a sprint, when
    /// the D500's power drops for a second or two while the rider pedals on (64 → 0 → 38 W, 10 → 0 → 139 W).
    /// </summary>
    static readonly TimeSpan CoastFor = TimeSpan.FromSeconds(3);
    /// <summary>...and the speed fell this far since (km/h, or this share of it); rising this much is a push again.</summary>
    const double CoastDropKmh = 1, CoastDropShare = 0.04, RiseKmh = 0.3;

    double _k;
    bool _learnt;
    double _steadyRpm, _steadyKmh;
    DateTime? _steadySince;
    DateTime _lastLearn, _lastGoodAt = DateTime.MinValue, _lastPushAt = DateTime.MinValue;
    double _lastGood;
    /// <summary>Since when the power is low (null: it is not), and the speed's highest and lowest since.</summary>
    DateTime? _lowSince;
    double _lowTopKmh, _lowBottomKmh;
    /// <summary>The power that ends coasting, as it was when coasting began (the target may go once the cadence is 0).</summary>
    double _coastEndW;

    /// <param name="gearRatio">The bike's gear on the trainer, wheel turns per crank turn (<see cref="BridgeConfig.TrainerGearRatio"/>).</param>
    public TrainerCadence(double gearRatio, double wheelCircumferenceM) => _k = gearRatio * wheelCircumferenceM * 0.06;

    /// <summary>km/h of the trainer per rpm of the cranks.</summary>
    public double KmhPerRpm => _k;
    /// <summary>The bike's gear as learnt (wheel turns per crank turn).</summary>
    public double GearRatio(double wheelCircumferenceM) => _k / (wheelCircumferenceM * 0.06);
    /// <summary>k came from the rider's own riding, not from the settings.</summary>
    public bool Learnt => _learnt;
    /// <summary>The last figure was the speed's, not the trainer's.</summary>
    public bool Replacing { get; private set; }
    /// <summary>The rider coasts: low power while the trainer's speed falls (the cadence is 0).</summary>
    public bool Coasting { get; private set; }

    /// <summary>The cadence to report for the trainer's latest figures.</summary>
    /// <param name="targetW">The power the trainer was told to hold (null: no power target, a simulation or nothing).</param>
    /// <param name="trustTrainer">The trainer's figure goes on without the speed's check (a sprint: under its sudden load
    /// the flywheel lags the pedals, and the speed said 78 rpm while the rider turned 90).</param>
    public double Next(double? trainerRpm, double speedKmh, int? powerW, DateTime now, int? targetW = null, bool trustTrainer = false)
    {
        double c = trainerRpm ?? 0, w = powerW ?? 0;
        Coasting = Coast(w, speedKmh, targetW, now);
        if (Coasting)
        {
            Replacing = false;
            _steadySince = null;
            return 0;
        }
        Learn(c, speedKmh, w, now);
        if (w >= PushW) _lastPushAt = now;
        double fromSpeed = speedKmh / _k;
        Replacing = !trustTrainer && _learnt && w >= PushW && speedKmh > 5 && (c <= 0 || Math.Abs(c - fromSpeed) > Math.Max(OffRpm, OffShare * fromSpeed));
        double result = Replacing ? fromSpeed
            : c > 0 ? c
            : speedKmh > 15 && now - _lastGoodAt < HoldZero && now - _lastPushAt < HoldUnpushed ? _lastGood
            : 0;
        if (Replacing || c > 0)
        {
            _lastGood = result;
            _lastGoodAt = now;
        }
        return result;
    }

    /// <summary>
    /// Low power (against the trainer's target) for <see cref="CoastFor"/> while the speed fell: the rider coasts. It
    /// ends when the power is back or the speed rises: only the rider's push speeds the flywheel up.
    /// </summary>
    bool Coast(double w, double speedKmh, int? targetW, DateTime now)
    {
        double lowW = Math.Max(PushW, LowShare * (targetW ?? 0));
        if (Coasting) lowW = Math.Max(lowW, _coastEndW);
        bool low = w < lowW;
        if (!low || _lowSince is null || speedKmh > _lowBottomKmh + RiseKmh)
        {
            _lowSince = low ? now : null;
            _lowTopKmh = _lowBottomKmh = speedKmh;
            return false;
        }
        _lowTopKmh = Math.Max(_lowTopKmh, speedKmh);
        _lowBottomKmh = Math.Min(_lowBottomKmh, speedKmh);
        bool coasting = now - _lowSince.Value >= CoastFor && _lowTopKmh - speedKmh >= Math.Max(CoastDropKmh, CoastDropShare * _lowTopKmh);
        if (coasting && !Coasting) _coastEndW = lowW;
        return coasting;
    }

    void Learn(double c, double speedKmh, double w, DateTime now)
    {
        if (c is < 50 or > 130 || w < 60 || speedKmh < 10)
        {
            _steadySince = null;
            return;
        }
        // steady means both: a cadence that holds while the speed moves is the trainer lagging, not the bike's gear
        if (_steadySince is null || Math.Abs(c - _steadyRpm) > SteadyRpm || Math.Abs(speedKmh - _steadyKmh) > Math.Max(1, 0.04 * _steadyKmh))
        {
            _steadySince = now;
            _steadyRpm = c;
            _steadyKmh = speedKmh;
            return;
        }
        var steady = now - _steadySince.Value;
        double k = speedKmh / c;
        bool near = Math.Abs(k - _k) / _k < NewGearShare;
        // the settings' gear is only a start: the first steady stretch is believed even when far from it
        if (steady >= SteadyFor && (near || !_learnt))
        {
            double a = _learnt ? Math.Min(1, (now - _lastLearn).TotalSeconds / 10) : 1;
            _k += (k - _k) * a;
            _learnt = true;
            _lastLearn = now;
        }
        else if (steady >= NewGearFor)
        {
            // a steady figure far from k for this long is no glitch (those last seconds): the bike's gear changed
            _k = k;
            _lastLearn = now;
        }
    }
}
