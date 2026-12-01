namespace TrainerBridge.Core;

/// <summary>What the trainer does in a ride.</summary>
public enum RideMode
{
    /// <summary>MyWhoosh's grades, ridden with the gears.</summary>
    Sim,
    /// <summary>The gears on a flat road (0 %).</summary>
    Flat,
    /// <summary>A power target: MyWhoosh's in its ERG workout, else the bridge's own ("+" and "−" / B change it).</summary>
    Erg,
}

/// <summary>
/// The rider's ride mode, B held in a ride goes to the next one: SIM, FLAT, ERG. Without a choice the mode is what
/// MyWhoosh asks for: ERG in its workout, SIM in free ride, FLAT after a workout or before MyWhoosh sends anything.
/// SIM is there only while MyWhoosh sends grades (it sends none during its ERG workout). A new ride, or MyWhoosh going
/// into or out of ERG by itself, ends the choice.
/// </summary>
public sealed class RideSwitch(int stepW, int maxW)
{
    /// <summary>The lowest own power, and the least power that counts as riding when the own ERG starts.</summary>
    public const int MinW = 50;
    public const int DefaultW = 150;

    /// <summary>What MyWhoosh does now: its ERG targets, its grades, and whether a workout just ended.</summary>
    public readonly record struct App(bool Erg, bool Grades, bool AfterWorkout);

    bool _forErg;

    /// <summary>The rider's choice; null: what MyWhoosh asks for.</summary>
    public RideMode? Choice { get; private set; }

    /// <summary>The rider chose a mode of their own.</summary>
    public bool On => Choice is not null;

    /// <summary>The own ERG power (kept for the next time, also across restarts).</summary>
    public int OwnW { get; private set; } = DefaultW;

    public int StepW => stepW;

    public static RideMode Default(App app) =>
        app.Erg ? RideMode.Erg : app.Grades && !app.AfterWorkout ? RideMode.Sim : RideMode.Flat;

    /// <summary>The modes there are now, in the switch's order.</summary>
    public static IReadOnlyList<RideMode> Available(App app) =>
        app.Grades && !app.Erg ? [RideMode.Sim, RideMode.Flat, RideMode.Erg] : [RideMode.Flat, RideMode.Erg];

    /// <summary>The mode now: the rider's choice while there is one, else what MyWhoosh asks for.</summary>
    public RideMode Mode(App app) => Choice is { } c && Available(app).Contains(c) ? c : Default(app);

    /// <summary>The bridge holds its own power now (ERG outside MyWhoosh's ERG workout).</summary>
    public bool OwnErg(App app) => Mode(app) == RideMode.Erg && !app.Erg;

    /// <summary>Where B held goes from here.</summary>
    public RideMode NextMode(App app)
    {
        var modes = Available(app).ToList();
        return modes[(modes.IndexOf(Mode(app)) + 1) % modes.Count];
    }

    /// <summary>
    /// B held: the next mode. Coming back to what MyWhoosh asks for ends the choice. The own ERG starts at the power
    /// ridden now (rounded to 5 W) so that nothing jumps, or at the last own power when the rider is not pedalling.
    /// </summary>
    public RideMode Next(App app, double powerNowW)
    {
        var next = NextMode(app);
        Choice = next == Default(app) ? null : next;
        _forErg = app.Erg;
        if (next == RideMode.Erg && !app.Erg && powerNowW >= MinW) OwnW = Clamp((int)Math.Round(powerNowW / 5) * 5);
        return next;
    }

    /// <summary>MyWhoosh's mode now; true when the choice ended because MyWhoosh itself went into or out of ERG.</summary>
    public bool Follow(bool appErg)
    {
        if (Choice is null || appErg == _forErg) return false;
        Choice = null;
        return true;
    }

    public void Clear() => Choice = null;

    /// <summary>"+" (1) or "−" / B (-1) in the own ERG.</summary>
    public void Step(int direction) => OwnW = Clamp(OwnW + direction * stepW);

    /// <summary>A saved own power (state.json), or one taken back.</summary>
    public void SetOwn(int w) => OwnW = w > 0 ? Clamp(w) : DefaultW;

    int Clamp(int w) => Math.Clamp(w, MinW, Math.Max(MinW, maxW));
}
