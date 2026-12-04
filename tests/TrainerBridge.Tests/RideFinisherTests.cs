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

    /// <summary>
    /// Every hold that asks first, on every screen, with the left Click in use (2026-12-04: A did nothing there): the
    /// right Click's A confirms; every other button of either puck cancels and does nothing else.
    /// </summary>
    [Fact]
    public void EveryQuestionOnEveryScreenTakesOnlyTheRightA()
    {
        var asking = MenuScreens.All
            .SelectMany(s => new[] { MenuKey.Main, MenuKey.HoldZ, MenuKey.HoldA, MenuKey.HoldB }
                .Where(k => s.Hold(k) is { ConfirmWith: not null }).Select(k => (Screen: s, Key: k)))
            .ToList();
        // closing MyWhoosh from both settings screens, save and exit from the pause menu and the workout summary
        Assert.Equal(["paused HoldB", "settings HoldZ", "settings: equipment HoldZ", "workout summary HoldB"],
            asking.Select(a => $"{a.Screen.Name} {a.Key}").Order().ToArray());

        // what each button sends while the question waits (the bridge asks AwaitsConfirm on the press)
        var answers = new List<(string Button, MenuKey Key)>();
        foreach (var letter in new[] { ClickButtons.Y, ClickButtons.Z, ClickButtons.A, ClickButtons.B })
            answers.Add(($"right {letter}", LeftClick.RightLetterMove(letter, leftInUse: true, confirming: true)!.Value));
        answers.Add(("right +", MenuKey.Activate));
        answers.Add(("right + held", MenuKey.Back));
        foreach (var b in LeftClick.Buttons)
            answers.Add(($"left {b}", LeftClick.MenuKeyOf(LeftClick.For(b, inMenu: true), confirming: true)!.Value));

        foreach (var (s, hold) in asking)
        {
            Assert.Null(s.Obc);   // a question needs the bridge's own frame: MyWhoosh's focus (OpenBikeControl) has none
            foreach (var (button, key) in answers)
            {
                var screen = new Screen();
                screen.Show(s);
                int clicks = 0;
                string? command = null;
                bool closing = false;
                var menus = new MenuNavigator(screen, new Pointer(_ => clicks++), new Front());
                menus.CommandRequested += c => command = c;
                menus.MyWhooshClosing += () => closing = true;
                Assert.Equal(s.Name, menus.Recognize()?.Screen.Name);
                Assert.Contains("press A to confirm", menus.Handle(hold));
                Assert.True(menus.AwaitsConfirm, $"{s.Name}: {hold} asks");
                string result = menus.Handle(key);
                Assert.False(menus.AwaitsConfirm, $"{s.Name}: {button} answers");
                if (button == "right A")
                {
                    var target = s.Hold(hold)!;
                    if (target.Command is { } cmd) Assert.Equal(cmd, command);
                    else Assert.True(clicks > 0, $"{s.Name}: {button} clicks {target.Name}: {result}");
                    Assert.Equal(target.Name == "close MyWhoosh", closing);
                }
                else
                {
                    Assert.Contains("cancelled", result);
                    Assert.Equal(0, clicks);
                    Assert.Null(command);
                    Assert.False(closing, $"{s.Name}: {button} must not close MyWhoosh");
                }
            }
        }
    }

    [Fact]
    public void WithNoQuestionCancelDoesNothing()
    {
        var screen = new Screen();
        screen.Show(MenuScreens.Settings);
        int clicks = 0;
        var menus = new MenuNavigator(screen, new Pointer(_ => clicks++), new Front());
        menus.Recognize();
        Assert.False(menus.AwaitsConfirm);
        Assert.Equal("nothing asked here", menus.Handle(MenuKey.Cancel));
        Assert.Equal(0, clicks);
    }
}
