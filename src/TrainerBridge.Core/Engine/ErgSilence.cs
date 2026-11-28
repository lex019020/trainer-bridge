namespace TrainerBridge.Core;

/// <summary>
/// Whether MyWhoosh's ERG is still on. While a workout runs MyWhoosh repeats the target every few seconds, and when ERG is
/// switched off with Gradient off it says nothing else, so a silence means ERG is off. But a workout stands still until
/// the rider pedals (before its start, after a stop) and MyWhoosh sends nothing then either: it sent 113 W once when the
/// workout loaded and the next only 5 s after the first pedal strokes, 3 minutes later. So the silence counts only while
/// the rider pedals; standing, the target is kept and the first strokes already meet it.
/// </summary>
public sealed class ErgSilence
{
    /// <summary>This long of pedalling without a target: ERG is off.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    double _quietSeconds;

    /// <summary>MyWhoosh sent a target.</summary>
    public void Target() => _quietSeconds = 0;

    /// <summary>Time passed (<paramref name="dt"/> seconds); true once the rider has pedalled for <see cref="Limit"/> without a target.</summary>
    public bool Tick(double dt, bool pedalling)
    {
        if (pedalling) _quietSeconds += dt;
        return _quietSeconds > Limit.TotalSeconds;
    }
}
