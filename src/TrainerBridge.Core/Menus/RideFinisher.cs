namespace TrainerBridge.Core.Menus;

/// <summary>
/// "Save and exit": takes MyWhoosh from the end of a ride or workout to the home screen by itself, one press per screen:
/// the workout summary is closed, the ride paused, End Ride, Upload (the ride is saved), the reward closed, a milestone
/// claimed, the streak rules closed, My Streak left. Asked for by a held button (<see cref="MenuScreens.SaveAndExit"/>);
/// a screen it does not know (the world's loading screen, a popup) is waited out; it gives up after a while.
/// </summary>
public sealed class RideFinisher(MenuNavigator menus, ScreenWatcher watcher, TimeSpan? timeout = null, TimeSpan? retry = null)
{
    readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(150);
    // the same screen still there this long after its press: press again (a lost click); Upload takes longer
    readonly TimeSpan _retry = retry ?? TimeSpan.FromSeconds(5);
    volatile bool _requested;
    DateTime _since, _pressed = DateTime.MinValue;
    string? _pressedOn;

    public bool Running => _requested;

    public void RunNow()
    {
        _since = DateTime.UtcNow;
        _pressedOn = null;
        _requested = true;
        Log.Info("save and exit: asked for");
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(600, ct); } catch (OperationCanceledException) { return; }
            try { Step(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"save and exit: {ex.Message}"); }
        }
    }

    /// <summary>One look and at most one press (also called by tests).</summary>
    public void Step()
    {
        if (!_requested) return;
        if (DateTime.UtcNow - _since > _timeout) { _requested = false; Log.Warn("save and exit: gave up (the home screen did not come)"); return; }
        var st = watcher.Look();
        if (!st.MyWhooshInFront || st.Menu?.Screen is not { } screen) return;   // unknown: loading, a popup
        if (screen == MenuScreens.Home) { _requested = false; Log.Info("save and exit: done, home screen"); return; }
        var wait = screen == MenuScreens.Summary || screen == MenuScreens.SummarySecondary || screen == MenuScreens.UnsavedRide ? _retry * 4 : _retry;
        if (_pressedOn == screen.Name && DateTime.UtcNow - _pressed < wait) return;  // its press is on the way
        string? what = Press(screen);
        if (what is null) return;
        _pressedOn = screen.Name;
        _pressed = DateTime.UtcNow;
        Log.Info($"save and exit: {screen.Name}: {what}");
    }

    string? Press(MenuScreen s)
    {
        if (s == MenuScreens.Ride) return menus.OpenRideMenu() ? "Menu" : null;
        var target = s == MenuScreens.Paused ? s.Targets.First(t => t.Name == "End Ride")
            : s == MenuScreens.WorkoutSummary || s == MenuScreens.Summary || s == MenuScreens.SummarySecondary || s == MenuScreens.UnsavedRide
              || s == MenuScreens.RideReward || s == MenuScreens.LevelUp || s == MenuScreens.Milestone || s == MenuScreens.StreakIntro ? s.Main
            : s == MenuScreens.MyStreak ? s.Back
            : null;
        return target is not null && menus.ClickAt(target.Area, target.Name) ? target.Name : null;
    }
}
