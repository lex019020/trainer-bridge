using TrainerBridge.Core;
using TrainerBridge.Core.Menus;

namespace TrainerBridge.Tests;

/// <summary>Hold Z, then A on the screens of MyWhoosh's start that have no power button: the bridge goes on to one.</summary>
public class MyWhooshCloserTests
{
    /// <summary>A fake MyWhoosh that goes through <paramref name="flow"/>, one screen per click; after the last it is gone.</summary>
    static (MenuNavigator Menus, MyWhooshCloser Closer, List<(int X, int Y)> Clicks, Func<bool> Closing) Start(params MenuScreen?[] flow)
    {
        var screen = new FakeScreen(flow[0]);
        var clicks = new List<(int X, int Y)>();
        var front = new FakeForeground();
        var pointer = new FakePointer(p =>
        {
            clicks.Add(p);
            if (clicks.Count < flow.Length) screen.Show(flow[clicks.Count]);
            else front.ProcessName = "explorer";
        });
        var menus = new MenuNavigator(screen, pointer, front);
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, front));
        var closer = new MyWhooshCloser(menus, watcher, retry: TimeSpan.FromMinutes(1));
        bool closing = false;
        menus.CommandRequested += c => { if (c == MenuScreens.CloseMyWhoosh) closer.RunNow(); };
        menus.MyWhooshClosing += () => closing = true;
        watcher.Look();
        return (menus, closer, clicks, () => closing);
    }

    static void Run(MyWhooshCloser closer)
    {
        for (int i = 0; i < 10 && closer.Running; i++) closer.Step();
    }

    [Fact]
    public void FromTheDeviceScreenThroughTheSettings()
    {
        foreach (var settings in new[] { MenuScreens.Settings, MenuScreens.SettingsEquipment })
        {
            var (menus, closer, clicks, closing) = Start(MenuScreens.Devices, settings);
            Assert.Contains("press A to confirm", menus.Handle(MenuKey.HoldZ));
            Assert.False(closer.Running);
            menus.Handle(MenuKey.Right);
            Assert.True(closer.Running);
            Assert.False(closing());                                  // not before the power button is pressed
            Run(closer);
            Assert.False(closer.Running);
            Assert.Equal([(1821, 80), (1615, 51)], clicks);           // the settings icon, the power button
            Assert.True(closing());
        }
    }

    [Fact]
    public void FromTheLoginThroughTheProfiles()
    {
        var (menus, closer, clicks, closing) = Start(MenuScreens.Login, MenuScreens.SelectProfile);
        menus.Handle(MenuKey.HoldZ);
        menus.Handle(MenuKey.Right);
        Run(closer);
        Assert.Equal([(60, 60), (1524, 66)], clicks);
        Assert.True(closing());
    }

    [Fact]
    public void AnotherScreenStopsIt()
    {
        var (menus, closer, clicks, closing) = Start(MenuScreens.Devices, MenuScreens.Home, MenuScreens.Settings);
        menus.Handle(MenuKey.HoldZ);
        menus.Handle(MenuKey.Right);
        Run(closer);
        Assert.False(closer.Running);
        Assert.Single(clicks);                                        // nothing pressed on the home screen
        Assert.False(closing());
    }
}
