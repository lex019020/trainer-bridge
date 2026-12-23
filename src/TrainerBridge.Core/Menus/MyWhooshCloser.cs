namespace TrainerBridge.Core.Menus;

/// <summary>
/// Closes MyWhoosh from a screen that has no power button of its own: the login (back to the profiles, their power
/// button) and the device screen at the start (its settings icon, the settings' power button). Asked for by holding Z,
/// then A (<see cref="MenuScreens.CloseMyWhoosh"/>). One press per screen, each only on a screen it recognises; any
/// other known screen means the rider went somewhere else, and it stops.
/// </summary>
public sealed class MyWhooshCloser(MenuNavigator menus, ScreenWatcher watcher, TimeSpan? timeout = null, TimeSpan? retry = null)
{
    readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(15);
    /// <summary>The same screen still there this long after its press: the click was lost, press again.</summary>
    readonly TimeSpan _retry = retry ?? TimeSpan.FromSeconds(3);
    volatile bool _requested;
    DateTime _since, _pressed = DateTime.MinValue;
    string? _pressedOn;
    bool _powerPressed;

    public bool Running => _requested;

    public void RunNow()
    {
        _since = DateTime.UtcNow;
        _pressedOn = null;
        _powerPressed = false;
        _requested = true;
        Log.Info("close MyWhoosh: asked for");
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(300, ct); } catch (OperationCanceledException) { return; }
            try { Step(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"close MyWhoosh: {ex.Message}"); }
        }
    }

    /// <summary>One look and at most one press (also called by tests).</summary>
    public void Step()
    {
        if (!_requested) return;
        if (DateTime.UtcNow - _since > _timeout) { Stop("gave up, no power button came"); return; }
        var st = watcher.Look();
        if (!st.MyWhooshInFront)
        {
            if (_powerPressed) Stop("done");
            return;
        }
        if (st.Menu?.Screen is not { } screen || MenuScreens.IsLoading(screen)) return;   // on its way
        if (Next(screen) is not { } target) { Stop($"stopped, {screen.Name} shows"); return; }
        if (_pressedOn == screen.Name && DateTime.UtcNow - _pressed < _retry) return;     // its press is on the way
        if (!menus.PressItem(target)) return;
        _powerPressed = target.Name == MenuScreens.CloseMyWhoosh;
        _pressedOn = screen.Name;
        _pressed = DateTime.UtcNow;
        Log.Info($"close MyWhoosh: {screen.Name}: {target.Name}");
    }

    void Stop(string why)
    {
        _requested = false;
        Log.Info($"close MyWhoosh: {why}");
    }

    /// <summary>What leads from a screen to the power button, or the button itself; null on any other screen.</summary>
    static MenuTarget? Next(MenuScreen s) => s.Name switch
    {
        ScreenName.Login => s.Back,
        ScreenName.Devices => MenuScreens.DevicesSettings,
        ScreenName.SelectProfile or ScreenName.Settings or ScreenName.SettingsEquipment => s.HoldZ,
        _ => null,
    };
}
