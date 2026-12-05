using System.Text.Json.Serialization;

namespace TrainerBridge.Core;

/// <summary>What the trainer does in a ride.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RideMode>))]
public enum RideMode
{
    /// <summary>MyWhoosh's grades, ridden with the gears.</summary>
    Sim,
    /// <summary>The gears on a flat road (0 %).</summary>
    Flat,
    /// <summary>A power target: MyWhoosh's in its ERG workout, else the bridge's own ("+" and "−" / B change it).</summary>
    Erg,
}

/// <summary>What MyWhoosh is doing, as far as the ride mode goes: each has its own remembered mode.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RideContext>))]
public enum RideContext
{
    /// <summary>Free ride (MyWhoosh sends grades), or a ride before MyWhoosh has sent anything.</summary>
    FreeRide,
    /// <summary>MyWhoosh's ERG workout (it sends power targets and no grades).</summary>
    Workout,
    /// <summary>After a workout: MyWhoosh rides on with the route's grades (FlatAfterWorkout).</summary>
    AfterWorkout,
}

/// <summary>
/// The ride mode, SIM, FLAT or ERG, B held in a ride goes to the next one. Each of MyWhoosh's modes (free ride, its
/// workout, after a workout) starts in its remembered mode (per MyWhoosh account in state.json), the first time in ERG
/// for a workout, SIM for free ride and FLAT after a workout. A workout starts in the mode set before it (B held on the
/// screens a workout starts from, <see cref="NextWorkoutStart"/>): B held within the workout changes that workout only
/// (<see cref="ThisWorkout"/>), so the next one starts as the last one did. Free ride and after a workout remember the
/// mode chosen last. SIM is there only while MyWhoosh sends grades: during its ERG workout it sends none, so there the
/// switch is ERG ↔ FLAT.
/// </summary>
public sealed class RideSwitch(int stepW, int maxW)
{
    /// <summary>The lowest own power, and the least power that counts as riding when the own ERG starts.</summary>
    public const int MinW = 50;
    public const int DefaultW = 150;

    /// <summary>What MyWhoosh does now: its ERG targets, its grades, and whether a workout just ended.</summary>
    public readonly record struct App(bool Erg, bool Grades, bool AfterWorkout);

    IDictionary<RideContext, RideMode> _remembered = new Dictionary<RideContext, RideMode>();

    /// <summary>
    /// The mode each of MyWhoosh's modes starts in (the riding account's; the engine swaps it in): a workout's start
    /// mode, free ride's and after-workout's chosen last. Another account's modes end <see cref="ThisWorkout"/>.
    /// </summary>
    public IDictionary<RideContext, RideMode> Remembered
    {
        get => _remembered;
        set
        {
            if (!ReferenceEquals(_remembered, value)) ThisWorkout = null;
            _remembered = value;
        }
    }

    /// <summary>The mode B held chose within the workout now: for this workout only (null: the start mode).</summary>
    public RideMode? ThisWorkout { get; private set; }

    /// <summary>
    /// The workout is over (or its ERG went off, or a new ride began): the next workout starts in the start mode, not
    /// in the one chosen within this one.
    /// </summary>
    public void EndWorkout() => ThisWorkout = null;

    /// <summary>The mode the next workout starts in (ERG or FLAT: MyWhoosh sends no grades in its workout).</summary>
    public RideMode WorkoutStart =>
        Remembered.TryGetValue(RideContext.Workout, out var m) && m is RideMode.Erg or RideMode.Flat ? m : FirstTime(RideContext.Workout);

    /// <summary>B held before a workout: the other start mode (remembered), for this workout too if one is on.</summary>
    public RideMode NextWorkoutStart()
    {
        var next = WorkoutStart == RideMode.Erg ? RideMode.Flat : RideMode.Erg;
        Remembered[RideContext.Workout] = next;
        ThisWorkout = null;
        return next;
    }

    /// <summary>The own ERG power (kept for the next time, also across restarts).</summary>
    public int OwnW { get; private set; } = DefaultW;

    public int StepW => stepW;

    public static RideContext Context(App app) =>
        app.Erg ? RideContext.Workout : app.AfterWorkout ? RideContext.AfterWorkout : RideContext.FreeRide;

    /// <summary>The mode the first time: what MyWhoosh asks for (FLAT after a workout).</summary>
    public static RideMode FirstTime(RideContext context) => context switch
    {
        RideContext.Workout => RideMode.Erg,
        RideContext.AfterWorkout => RideMode.Flat,
        _ => RideMode.Sim,
    };

    /// <summary>The modes there are now, in the switch's order.</summary>
    public static IReadOnlyList<RideMode> Available(App app) =>
        app.Grades && !app.Erg ? [RideMode.Sim, RideMode.Flat, RideMode.Erg] : [RideMode.Flat, RideMode.Erg];

    /// <summary>
    /// The mode now: in a workout the one chosen within it, else the remembered one for this MyWhoosh mode, else the
    /// first-time one; FLAT when none can be.
    /// </summary>
    public RideMode Mode(App app)
    {
        var context = Context(app);
        var available = Available(app);
        if (context == RideContext.Workout && ThisWorkout is { } chosen && available.Contains(chosen)) return chosen;
        if (Remembered.TryGetValue(context, out var last) && available.Contains(last)) return last;
        var first = FirstTime(context);
        return available.Contains(first) ? first : RideMode.Flat;
    }

    /// <summary>
    /// The mode now is the remembered one for this MyWhoosh mode, not one chosen within this workout (nor when the
    /// remembered one is not there now: SIM chosen, and MyWhoosh sends no grades, gives FLAT, and status said "chosen
    /// last time" for it).
    /// </summary>
    public bool Remembers(App app) =>
        !ChosenInWorkout(app) && Remembered.TryGetValue(Context(app), out var last) && last == Mode(app);

    /// <summary>The mode now was chosen with B held within this workout.</summary>
    public bool ChosenInWorkout(App app) => Context(app) == RideContext.Workout && ThisWorkout is { } m && m == Mode(app);

    /// <summary>The bridge holds its own power now (ERG outside MyWhoosh's ERG workout).</summary>
    public bool OwnErg(App app) => Mode(app) == RideMode.Erg && !app.Erg;

    /// <summary>Where B held goes from here.</summary>
    public RideMode NextMode(App app)
    {
        var modes = Available(app).ToList();
        return modes[(modes.IndexOf(Mode(app)) + 1) % modes.Count];
    }

    /// <summary>
    /// B held: the next mode, in a workout for this workout only, otherwise remembered for this MyWhoosh mode. The own
    /// ERG starts at the power ridden now (rounded to 5 W) so that nothing jumps, or at the last own power when the
    /// rider is not pedalling.
    /// </summary>
    public RideMode Next(App app, double powerNowW)
    {
        var next = NextMode(app);
        if (Context(app) == RideContext.Workout) ThisWorkout = next;
        else Remembered[Context(app)] = next;
        if (next == RideMode.Erg && !app.Erg && powerNowW >= MinW) OwnW = Clamp((int)Math.Round(powerNowW / 5) * 5);
        return next;
    }

    /// <summary>"+" (1) or "−" / B (-1) in the own ERG.</summary>
    public void Step(int direction) => OwnW = Clamp(OwnW + direction * stepW);

    /// <summary>A saved own power (state.json), or one taken back.</summary>
    public void SetOwn(int w) => OwnW = w > 0 ? Clamp(w) : DefaultW;

    int Clamp(int w) => Math.Clamp(w, MinW, Math.Max(MinW, maxW));
}
