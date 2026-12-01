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
/// workout, after a workout) starts in the mode the rider chose for it last time (remembered per MyWhoosh account in
/// state.json), the first time in ERG for a workout, SIM for free ride and FLAT after a workout. SIM is there only while
/// MyWhoosh sends grades: during its ERG workout it sends none, so there the switch is ERG ↔ FLAT.
/// </summary>
public sealed class RideSwitch(int stepW, int maxW)
{
    /// <summary>The lowest own power, and the least power that counts as riding when the own ERG starts.</summary>
    public const int MinW = 50;
    public const int DefaultW = 150;

    /// <summary>What MyWhoosh does now: its ERG targets, its grades, and whether a workout just ended.</summary>
    public readonly record struct App(bool Erg, bool Grades, bool AfterWorkout);

    /// <summary>The mode chosen last in each of MyWhoosh's modes (the riding account's; the engine swaps it in).</summary>
    public IDictionary<RideContext, RideMode> Remembered { get; set; } = new Dictionary<RideContext, RideMode>();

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

    /// <summary>The mode now: the one chosen last for this MyWhoosh mode, else the first-time one; FLAT when neither can be.</summary>
    public RideMode Mode(App app)
    {
        var context = Context(app);
        var available = Available(app);
        if (Remembered.TryGetValue(context, out var last) && available.Contains(last)) return last;
        var first = FirstTime(context);
        return available.Contains(first) ? first : RideMode.Flat;
    }

    /// <summary>
    /// The mode now is the one chosen last for this MyWhoosh mode (not when that one is not there now: SIM chosen, and
    /// MyWhoosh sends no grades, gives FLAT, and status said "chosen last time" for it).
    /// </summary>
    public bool Remembers(App app) => Remembered.TryGetValue(Context(app), out var last) && last == Mode(app);

    /// <summary>The bridge holds its own power now (ERG outside MyWhoosh's ERG workout).</summary>
    public bool OwnErg(App app) => Mode(app) == RideMode.Erg && !app.Erg;

    /// <summary>Where B held goes from here.</summary>
    public RideMode NextMode(App app)
    {
        var modes = Available(app).ToList();
        return modes[(modes.IndexOf(Mode(app)) + 1) % modes.Count];
    }

    /// <summary>
    /// B held: the next mode, remembered for this MyWhoosh mode. The own ERG starts at the power ridden now (rounded to
    /// 5 W) so that nothing jumps, or at the last own power when the rider is not pedalling.
    /// </summary>
    public RideMode Next(App app, double powerNowW)
    {
        var next = NextMode(app);
        Remembered[Context(app)] = next;
        if (next == RideMode.Erg && !app.Erg && powerNowW >= MinW) OwnW = Clamp((int)Math.Round(powerNowW / 5) * 5);
        return next;
    }

    /// <summary>"+" (1) or "−" / B (-1) in the own ERG.</summary>
    public void Step(int direction) => OwnW = Clamp(OwnW + direction * stepW);

    /// <summary>A saved own power (state.json), or one taken back.</summary>
    public void SetOwn(int w) => OwnW = w > 0 ? Clamp(w) : DefaultW;

    int Clamp(int w) => Math.Clamp(w, MinW, Math.Max(MinW, maxW));
}
