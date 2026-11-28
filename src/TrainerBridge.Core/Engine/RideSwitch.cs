namespace TrainerBridge.Core;

/// <summary>
/// The rider's ERG/SIM switch (B held in a ride): the opposite of what MyWhoosh asks for. In its ERG workout the bridge
/// rides the virtual gears on a flat road; in free ride it holds a power of its own, which "+" and B change. A new ride
/// or MyWhoosh switching ERG on or off by itself ends it: from then on MyWhoosh decides again.
/// </summary>
public sealed class RideSwitch(int stepW, int maxW)
{
    /// <summary>The lowest own power, and the least power that counts as riding when the own ERG starts.</summary>
    public const int MinW = 50;
    public const int DefaultW = 150;

    bool _forErg;

    /// <summary>Switched: the opposite of MyWhoosh's mode.</summary>
    public bool On { get; private set; }

    /// <summary>The own ERG power (kept for the next time, also across restarts).</summary>
    public int OwnW { get; private set; } = DefaultW;

    public int StepW => stepW;

    /// <summary>The own ERG holds the power now (MyWhoosh is not in ERG).</summary>
    public bool OwnErg(bool appErg) => On && !appErg;

    /// <summary>The workout is ridden with the gears now (MyWhoosh is in ERG).</summary>
    public bool Gears(bool appErg) => On && appErg;

    /// <summary>
    /// Switches. The own ERG starts at the power ridden now (rounded to 5 W) so that nothing jumps, or at the last
    /// own power when the rider is not pedalling.
    /// </summary>
    public void Toggle(bool appErg, double powerNowW)
    {
        On = !On;
        _forErg = appErg;
        if (On && !appErg && powerNowW >= MinW) OwnW = Clamp((int)Math.Round(powerNowW / 5) * 5);
    }

    /// <summary>MyWhoosh's mode now; true when the switch ended because MyWhoosh itself went into or out of ERG.</summary>
    public bool Follow(bool appErg)
    {
        if (!On || appErg == _forErg) return false;
        On = false;
        return true;
    }

    public void Clear() => On = false;

    /// <summary>"+" (1) or B (-1) in the own ERG.</summary>
    public void Step(int direction) => OwnW = Clamp(OwnW + direction * stepW);

    /// <summary>A saved own power (state.json), or one taken back.</summary>
    public void SetOwn(int w) => OwnW = w > 0 ? Clamp(w) : DefaultW;

    int Clamp(int w) => Math.Clamp(w, MinW, Math.Max(MinW, maxW));
}
