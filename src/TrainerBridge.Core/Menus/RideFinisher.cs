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
        var wait = Uploads.Contains(screen.Name) ? _retry * 4 : _retry;
        if (_pressedOn == screen.Name && DateTime.UtcNow - _pressed < wait) return;  // its press is on the way
        string? what = Press(screen);
        if (what is null) return;
        _pressedOn = screen.Name;
        _pressed = DateTime.UtcNow;
        Log.Info($"save and exit: {screen.Name}: {what}");
    }

    /// <summary>What is pressed on each screen on the way home (the riding view: its Menu button); any other is waited out.</summary>
    static readonly Dictionary<string, Func<MenuScreen, MenuTarget?>> Presses = new()
    {
        [ScreenName.Paused] = _ => MenuScreens.PausedEndRide,
        [ScreenName.WorkoutSummary] = s => s.Main,          // close
        [ScreenName.RideSummary] = s => s.Main,             // Upload
        [ScreenName.RideSummarySecondary] = s => s.Main,
        [ScreenName.UnsavedRide] = s => s.Main,
        [ScreenName.RideReward] = s => s.Main,              // close
        [ScreenName.LevelUp] = s => s.Main,                 // Claim
        [ScreenName.Milestone] = s => s.Main,               // Claim Rewards
        [ScreenName.StreakIntro] = s => s.Main,             // close
        [ScreenName.MyStreak] = s => s.Back,
    };

    /// <summary>The screens whose press uploads the ride: it takes longer before the press counts as lost.</summary>
    static readonly HashSet<string> Uploads = [ScreenName.RideSummary, ScreenName.RideSummarySecondary, ScreenName.UnsavedRide];

    string? Press(MenuScreen s)
    {
        if (s == MenuScreens.Ride) return menus.OpenRideMenu() ? "Menu" : null;
        var target = Presses.TryGetValue(s.Name, out var press) ? press(s) : null;
        return target is not null && menus.PressItem(target) ? target.Name : null;
    }
}
