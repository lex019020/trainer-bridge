using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

/// <summary>Save and exit on a fake MyWhoosh: each press of the bridge brings the next screen of the end of a workout.</summary>
public class RideFinisherTests
{
    sealed class Screen : IScreen
    {
        const int W = 1920, H = 1080;
        byte[] _px = new byte[W * H * 4];
        public (int Width, int Height) Size => (W, H);
        public void Show(MenuScreen? s)
        {
            _px = new byte[W * H * 4];
            Fill(0, 0, W, H, 0x777777);
            if (s is not null) foreach (var p in s.Probes) Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        }
        void Fill(int x, int y, int w, int h, int rgb)
        {
            for (int yy = y; yy < y + h; yy++)
                for (int xx = x; xx < x + w; xx++)
                {
                    int i = (yy * W + xx) * 4;
                    _px[i] = (byte)rgb; _px[i + 1] = (byte)(rgb >> 8); _px[i + 2] = (byte)(rgb >> 16);
                }
        }
        public byte[] Capture(int x, int y, int width, int height, out int stride)
        {
            stride = width * 4;
            var r = new byte[stride * height];
            for (int row = 0; row < height; row++) Buffer.BlockCopy(_px, ((y + row) * W + x) * 4, r, row * stride, stride);
            return r;
        }
        public string SaveJpeg(string dir, string tag) => "";
    }

    sealed class Pointer(Action<(int, int)> onClick) : IPointer
    {
        public void Click(int x, int y) => onClick((x, y));
        public void Wheel(int x, int y, int notches, bool horizontal = false) { }
        public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { }
    }

    sealed class Front : IForegroundApp { public string ProcessName => "MyWhoosh"; }

    [Fact]
    public void HoldBThenAOnTheWorkoutSummaryEndsUploadsAndGoesHome()
    {
        var screen = new Screen();
        MenuScreen?[] flow =
        [
            MenuScreens.WorkoutSummary, MenuScreens.Ride, MenuScreens.Paused, MenuScreens.SummarySecondary,
            null, // the world's loading screen after Upload
            MenuScreens.RideReward, MenuScreens.Milestone, MenuScreens.StreakIntro, MenuScreens.MyStreak, MenuScreens.Home,
        ];
        int at = 0;
        var pressed = new List<string>();
        var pointer = new Pointer(_ =>
        {
            pressed.Add(flow[at]!.Name);
            at++;
            screen.Show(flow[at]);
        });
        screen.Show(flow[0]);
        var menus = new MenuNavigator(screen, pointer, new Front());
        var watcher = new ScreenWatcher(menus, new JunctionChooser(screen, pointer, new Front()));
        var finisher = new RideFinisher(menus, watcher);
        menus.CommandRequested += c => { if (c == MenuScreens.SaveAndExit) finisher.RunNow(); };

        watcher.Look();
        Assert.Contains("press A to confirm", menus.Handle(MenuKey.HoldB));   // asks first: it ends the ride
        Assert.False(finisher.Running);
        Assert.Equal("command save and exit", menus.Handle(MenuKey.Right));
        Assert.True(finisher.Running);

        for (int i = 0; i < 30 && finisher.Running; i++)
        {
            if (flow[at] is null) { finisher.Step(); at++; screen.Show(flow[at]); continue; } // loading: nothing to press
            finisher.Step();
        }
        Assert.False(finisher.Running);
        Assert.Equal(MenuScreens.Home, flow[at]);
        Assert.Equal(["workout summary", "ride", "paused", "ride summary (secondary power)", "ride reward", "milestone",
            "streak intro", "my streak"], pressed);
    }

    [Fact]
    public void AnyOtherButtonCancelsTheQuestion()
    {
        var screen = new Screen();
        screen.Show(MenuScreens.Paused);
        var menus = new MenuNavigator(screen, new Pointer(_ => { }), new Front());
        string? command = null;
        menus.CommandRequested += c => command = c;
        menus.Recognize();
        Assert.Contains("press A to confirm", menus.Handle(MenuKey.HoldB));
        Assert.Contains("cancelled", menus.Handle(MenuKey.Left));
        Assert.Null(command);
    }

    [Fact]
    public void ClosingMyWhooshWaitsForItsAnswer()
    {
        // the bridge asks the navigator on a press: while it waits, the right Click's A answers even with the left in use
        var screen = new Screen();
        screen.Show(MenuScreens.Settings);
        var menus = new MenuNavigator(screen, new Pointer(_ => { }), new Front());
        menus.Recognize();
        Assert.False(menus.AwaitsConfirm);
        Assert.Contains("press A to confirm", menus.Handle(MenuKey.HoldZ));
        Assert.True(menus.AwaitsConfirm);
        Assert.Contains("cancelled", menus.Handle(MenuKey.Left));
        Assert.False(menus.AwaitsConfirm);
    }
}
