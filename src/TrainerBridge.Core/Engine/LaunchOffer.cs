using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core;

/// <summary>
/// What the offer to start MyWhoosh shows: nothing, the offer (hold Y), the question (A confirms), or that the Zwift app
/// runs first to enable the left Click (<see cref="ZwiftFirst"/>): starting (wait), then looking for devices (press the
/// left Click now: made to stand out), then it has the Click and closes.
/// </summary>
public enum LaunchStage { None, Offer, Confirm, Zwift, ZwiftPress, ZwiftDone }

/// <summary>
/// While MyWhoosh is not running, the Click is left to sleep (no keep-alive). When it wakes up and connects (a press),
/// the bridge offers to start MyWhoosh: hold Y, then A confirms (two different buttons, so a stray press does not start
/// it); any other button cancels. The offer goes away after a while, or as soon as MyWhoosh runs.
/// </summary>
public sealed class LaunchOffer(IAppLauncher app, int holdMs, TimeSpan? showFor = null, TimeSpan? confirmFor = null,
    TimeSpan? checkEvery = null)
{
    // looking for the process takes a few ms: done in the tick every 2 s, never on a press (shifting must stay instant)
    readonly TimeSpan _checkEvery = checkEvery ?? TimeSpan.FromSeconds(2);
    DateTime _checked = DateTime.MinValue;
    bool _running, _runsHere;
    readonly object _gate = new();
    readonly TimeSpan _showFor = showFor ?? TimeSpan.FromSeconds(30);
    readonly TimeSpan _confirmFor = confirmFor ?? TimeSpan.FromSeconds(5);
    DateTime _until, _yDownUtc;
    ClickButtons _owned;
    bool _wasConnected, _yDown;
    int _hold;

    public LaunchStage Stage { get; private set; }
    public event Action<LaunchStage>? Changed;
    /// <summary>
    /// Y held for the offer: started (when it went down; it fires after the hold time), fired (the question comes), or let
    /// go too early. The hints fill the ring around the Y badge with it, as for every other held button.
    /// </summary>
    public event Action<HoldStage, DateTime>? Holding;

    /// <summary>Buttons went down: true when the offer took them (the bridge then does nothing else with them).</summary>
    public bool Pressed(ClickButtons pressed)
    {
        LaunchStage? changed = null;
        bool launch = false;
        DateTime? held = null;
        lock (_gate)
        {
            switch (Stage)
            {
                case LaunchStage.None:
                    if (_running) return false;
                    changed = Set(LaunchStage.Offer, _showFor);       // the first press only shows the offer
                    break;
                case LaunchStage.Offer:
                    _until = DateTime.UtcNow + _showFor;
                    if (pressed.HasFlag(ClickButtons.Y)) held = StartHold();
                    break;
                default:
                    launch = pressed == ClickButtons.A;               // A confirms, anything else cancels
                    changed = Set(LaunchStage.None, TimeSpan.Zero);
                    if (!launch) Log.Info("launch offer: cancelled");
                    break;
            }
            _owned |= pressed;
        }
        if (changed is { } c) Changed?.Invoke(c);
        if (held is { } down) Holding?.Invoke(HoldStage.Started, down);
        if (launch)
        {
            Log.Info("launch offer: starting MyWhoosh");
            try { if (!app.Launch()) Log.Warn("launch offer: MyWhoosh did not start"); }
            catch (Exception ex) { Log.Warn($"launch offer: {ex.Message}"); }
        }
        return true;
    }

    /// <summary>Buttons let go: returns those whose press the offer took (they are its, not the bridge's).</summary>
    public ClickButtons Released(ClickButtons released)
    {
        ClickButtons mine;
        DateTime? early = null;
        lock (_gate)
        {
            if (released.HasFlag(ClickButtons.Y))
            {
                if (_yDown && Stage == LaunchStage.Offer) early = _yDownUtc;   // let go before it fired
                _yDown = false;
            }
            mine = released & _owned;
            _owned &= ~released;
        }
        if (early is { } down) Holding?.Invoke(HoldStage.Released, down);
        return mine;
    }

    /// <summary>A few times a second: the Click woke up (offer), the offer ran out, or MyWhoosh started.</summary>
    /// <param name="appConnected">
    /// MyWhoosh is connected to the bridge: it runs, maybe on a tablet or another PC. Looking only at this PC's
    /// processes, the offer came at every reconnect of the Click and took its presses for 30 s (review 2026-12-04).
    /// </param>
    public void Tick(bool clickConnected, bool appConnected = false)
    {
        LaunchStage? changed = null;
        lock (_gate)
        {
            if (DateTime.UtcNow - _checked >= _checkEvery) { _runsHere = app.IsRunning; _checked = DateTime.UtcNow; }
            _running = _runsHere || appConnected;
            bool woke = clickConnected && !_wasConnected;
            _wasConnected = clickConnected;
            if (Stage != LaunchStage.None && (DateTime.UtcNow > _until || _running))
                changed = Set(LaunchStage.None, TimeSpan.Zero);
            else if (woke && Stage == LaunchStage.None && !_running)
                changed = Set(LaunchStage.Offer, _showFor);
        }
        if (changed is { } c) Changed?.Invoke(c);
    }

    /// <summary>Y went down on the offer: the question comes once it has been held long enough. Returns when it went down.</summary>
    DateTime StartHold()
    {
        _yDown = true;
        var down = _yDownUtc = DateTime.UtcNow;
        int id = ++_hold;
        _ = Task.Delay(holdMs).ContinueWith(_ =>
        {
            LaunchStage? changed = null;
            lock (_gate)
                if (id == _hold && _yDown && Stage == LaunchStage.Offer) changed = Set(LaunchStage.Confirm, _confirmFor);
            if (changed is not { } c) return;
            Holding?.Invoke(HoldStage.Fired, down);
            Changed?.Invoke(c);
        });
        return down;
    }

    LaunchStage Set(LaunchStage stage, TimeSpan showFor)
    {
        Stage = stage;
        _until = DateTime.UtcNow + showFor;
        Log.Info($"launch offer: {stage}");
        return stage;
    }
}
