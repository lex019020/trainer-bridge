using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

public class MenuTests
{
    /// <summary>A 1920×1080 BGRA screen: grey, with the probe colours of a screen painted in (or a real screenshot).</summary>
    sealed class FakeScreen : IScreen
    {
        public const int W = 1920, H = 1080;
        public readonly byte[] Px = new byte[W * H * 4];

        public FakeScreen(MenuScreen? s = null)
        {
            Fill(0, 0, W, H, 0x777777);
            if (s is not null) foreach (var p in s.Probes) Fill(p.X - 5, p.Y - 5, 11, 11, p.Rgb);
        }

        public void Fill(int x, int y, int w, int h, int rgb)
        {
            for (int yy = Math.Max(0, y); yy < Math.Min(H, y + h); yy++)
                for (int xx = Math.Max(0, x); xx < Math.Min(W, x + w); xx++)
                {
                    int i = (yy * W + xx) * 4;
                    Px[i] = (byte)rgb; Px[i + 1] = (byte)(rgb >> 8); Px[i + 2] = (byte)(rgb >> 16); Px[i + 3] = 255;
                }
        }

        public static FakeScreen FromFile(string path)
        {
            var s = new FakeScreen();
            using var src = new Bitmap(path);
            using var bmp = new Bitmap(src, new Size(W, H));
            var data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < H; y++) Marshal.Copy(data.Scan0 + y * data.Stride, s.Px, y * W * 4, W * 4); }
            finally { bmp.UnlockBits(data); }
            return s;
        }

        public (int Width, int Height) Size => (W, H);

        public byte[] Capture(int x, int y, int width, int height, out int stride)
        {
            stride = width * 4;
            var r = new byte[stride * height];
            for (int row = 0; row < height; row++) Buffer.BlockCopy(Px, ((y + row) * W + x) * 4, r, row * stride, stride);
            return r;
        }

        public string SaveJpeg(string dir, string tag) => throw new NotSupportedException();
    }

    sealed class FakePointer : IPointer
    {
        public List<(int X, int Y)> Clicks { get; } = [];
        public void Click(int x, int y) => Clicks.Add((x, y));
    }

    sealed class Front(string name) : IForegroundApp { public string ProcessName { get; set; } = name; }

    static (MenuNavigator Nav, FakePointer Pointer, List<byte> Obc) Make(FakeScreen screen, string front = "MyWhoosh")
    {
        var pointer = new FakePointer();
        var obc = new List<byte>();
        return (new MenuNavigator(screen, pointer, new Front(front), obc.Add), pointer, obc);
    }

    [Fact]
    public void EveryScreenIsRecognisedFromItsProbes()
    {
        foreach (var s in MenuScreens.All)
        {
            var (nav, _, _) = Make(new FakeScreen(s));
            Assert.Equal(s.Name, nav.Recognize()?.Screen.Name);
        }
        Assert.Null(Make(new FakeScreen()).Nav.Recognize());
    }

    [Fact]
    public void PlusAndBWalkThroughTheItemsAndAPressesTheSelectedOne()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Home));
        Assert.Equal("Free Ride", nav.Recognize()!.Current!.Name);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Next);
        Assert.Equal("calendar", nav.Last!.Current!.Name);
        nav.Handle(MenuKey.Prev);
        Assert.Equal("Workout", nav.Last!.Current!.Name);
        Assert.Empty(pointer.Clicks);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((851, 439), pointer.Clicks.Single());
        // Y: the main button (Free Ride), Z: nothing on the home screen
        Assert.Contains("clicked Free Ride", nav.Handle(MenuKey.Main));
        Assert.Equal("no back here", nav.Handle(MenuKey.Back));
        Assert.Equal(2, pointer.Clicks.Count);
    }

    [Fact]
    public void ClosingMyWhooshNeedsASecondPress()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Settings));
        nav.Recognize();
        nav.Handle(MenuKey.Prev); // from the first item back to the last one: close MyWhoosh
        Assert.Equal("close MyWhoosh", nav.Last!.Current!.Name);
        Assert.Contains("again", nav.Handle(MenuKey.Activate));
        Assert.Empty(pointer.Clicks);
        Assert.Equal("close MyWhoosh", nav.Last!.Pending?.Name);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1615, 51), pointer.Clicks.Single());
        // another button in between cancels the waiting press
        nav.Handle(MenuKey.Activate);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Activate);
        Assert.Single(pointer.Clicks);
    }

    [Fact]
    public void ScreensWithMyWhooshFocusUseOpenBikeControlButtons()
    {
        var (nav, pointer, obc) = Make(new FakeScreen(MenuScreens.Worlds));
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Prev);
        nav.Handle(MenuKey.Activate);
        Assert.Equal(new byte[] { 0x13, 0x12, 0x14 }, obc);
        nav.Handle(MenuKey.Back);
        Assert.Equal((60, 60), pointer.Clicks.Single());
    }

    [Fact]
    public void NothingIsClickedWhenMyWhooshIsNotInFront()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Paused), front: "explorer");
        Assert.Contains("explorer is in front", nav.Handle(MenuKey.Main));
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void TheRideViewIsNotAMenuButLongYOpensThePauseMenu()
    {
        var (nav, pointer, _) = Make(new FakeScreen(MenuScreens.Ride));
        Assert.Equal("not in a menu", nav.Handle(MenuKey.Next));
        Assert.True(nav.OpenRideMenu());
        Assert.Equal((92, 1030), pointer.Clicks.Single());
        Assert.False(Make(new FakeScreen(MenuScreens.Home)).Nav.OpenRideMenu());
    }

    [Fact]
    public void CalendarItemsAreThePlannedWorkoutCards()
    {
        var screen = new FakeScreen(MenuScreens.Calendar);
        foreach (var (x, y) in new[] { (513, 344), (1419, 549) }) // a card on Wednesday of the first full row, Sunday of the next
        {
            screen.Fill(x + 19, y + 63, 178, 113, 0xFFFFFF);
            screen.Fill(x + 30, y + 82, 26, 26, 0x3B465A);
        }
        screen.Fill(60 + 30, 755 + 60, 300, 100, 0x2A2A30); // something dark that is not a card
        var (nav, pointer, _) = Make(screen);
        var s = nav.Recognize()!;
        Assert.Equal(2, s.Targets.Count);
        nav.Handle(MenuKey.Next);
        nav.Handle(MenuKey.Activate);
        Assert.Equal((1419 + 19 + 89, 549 + 63 + 56), pointer.Clicks.Single());
    }

    /// <summary>The probes against the real screenshots of the menu walk (only on the developer's PC: not in git).</summary>
    [Fact]
    public void RealScreenshotsAreRecognised()
    {
        var dir = FindScreenshots();
        if (dir is null) return;
        var expected = new Dictionary<string, string?>
        {
            ["00-start"] = "home", ["01-freeride"] = "worlds", ["03-belgium-select"] = "routes", ["07-routes-select"] = "routes",
            ["11-ride"] = "ride", ["ride-hud-2"] = "ride", ["13-ride-menu"] = "paused", ["14-end-ride"] = "ride summary",
            ["15-discard"] = "discard", ["17-workout"] = "workouts", ["18-all-workouts"] = "workout list",
            ["37-categories"] = "workout categories", ["39-workout-card"] = "workout", ["22-calendar"] = "calendar",
            ["23-cal-workout"] = "calendar day", ["25-settings"] = "settings", ["26-settings-equipment"] = "settings: equipment",
            ["28-devices"] = "devices", ["32-cadence-tap"] = "available devices", ["10-ride-start"] = null,
            ["50-select-profile"] = "select profile",
        };
        foreach (var (name, screen) in expected)
        {
            var file = Directory.GetFiles(dir, name + ".*").FirstOrDefault();
            if (file is null) continue;
            var (nav, _, _) = Make(FakeScreen.FromFile(file));
            var s = nav.Recognize();
            Assert.True(screen == s?.Screen.Name, $"{name}: expected {screen ?? "none"}, got {s?.Screen.Name ?? "none"}");
            if (name == "22-calendar") Assert.Equal(4, s!.Targets.Count); // cards on the 25th, 26th, 28th and 29th
            if (name == "32-cadence-tap") Assert.Single(s!.Targets);    // one device found: one Pair button
        }
    }

    static string? FindScreenshots()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "screenshots", "menus");
            if (File.Exists(Path.Combine(d.FullName, "TrainerBridge.sln"))) return Directory.Exists(candidate) ? candidate : null;
        }
        return null;
    }
}
