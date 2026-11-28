using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core.Menus;
using Xunit;

namespace TrainerBridge.Tests;

public class ShapeTests
{
    const int W = 800, H = 500;

    /// <summary>Draws a little screen (antialiased, like MyWhoosh) and returns its BGRA pixels.</summary>
    static byte[] Screen(Action<Graphics> draw, Color? page = null, bool gradient = false)
    {
        using var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (gradient)
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(244, 245, 248), Color.FromArgb(205, 205, 245), 20f))
                    g.FillRectangle(lg, 0, 0, W, H);
            else g.Clear(page ?? Color.FromArgb(243, 244, 246));
            draw(g);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[W * H * 4];
        for (int y = 0; y < H; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * W * 4, W * 4);
        bmp.UnlockBits(data);
        return px;
    }

    static GraphicsPath Rounded(float x, float y, float w, float h, float tl, float tr, float br, float bl)
    {
        var p = new GraphicsPath();
        void Arc(float ax, float ay, float r, float start) { if (r > 0) p.AddArc(ax, ay, 2 * r, 2 * r, start, 90); else p.AddLine(ax, ay, ax, ay); }
        Arc(x, y, tl, 180);
        Arc(x + w - 2 * tr, y, tr, 270);
        Arc(x + w - 2 * br, y + h - 2 * br, br, 0);
        Arc(x, y + h - 2 * bl, bl, 90);
        p.CloseFigure();
        return p;
    }

    static Shape Find(byte[] px, Area a) => ShapeFinder.Find(px, W * 4, W, H, a) ?? throw new Xunit.Sdk.XunitException("no shape");

    static void Near(int expected, int actual, int tolerance = 2, string what = "") =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{what}: expected {expected}±{tolerance}, got {actual}");

    [Fact]
    public void ARoundedCardOnAGradientIsFoundWithItsRadius()
    {
        // an orange card with a white word on it, the page behind it a lavender gradient (the workout screen)
        var px = Screen(g =>
        {
            using var card = Rounded(200, 120, 300, 240, 20, 20, 20, 20);
            g.FillPath(Brushes.DarkOrange, card);
            g.DrawString("Workout", new Font("Segoe UI", 24, FontStyle.Bold), Brushes.White, 220, 300);
        }, gradient: true);
        var s = Find(px, new Area(205, 125, 290, 230));          // the item's area a little inside the card
        Near(200, s.X, what: "x"); Near(120, s.Y, what: "y"); Near(300, s.W, what: "w"); Near(240, s.H, what: "h");
        foreach (var r in new[] { s.TopLeft, s.TopRight, s.BottomRight, s.BottomLeft }) Near(20, r, what: "radius");
    }

    [Fact]
    public void AnOutlinedPillIsFoundByItsBorder()
    {
        // MyWhoosh's white "End Ride" / "Cancel": white on white, a thin dark border, the word in the middle
        var px = Screen(g =>
        {
            using var pill = Rounded(150, 200, 420, 80, 40, 40, 40, 40);
            g.FillPath(Brushes.White, pill);
            using var border = new Pen(Color.FromArgb(40, 44, 52), 2.5f);
            g.DrawPath(border, pill);
            g.DrawString("End Ride", new Font("Segoe UI", 20, FontStyle.Bold), Brushes.Black, 300, 222);
        });
        var s = Find(px, new Area(160, 205, 400, 70));
        Near(150, s.X, what: "x"); Near(420, s.W, 3, "w"); Near(80, s.H, 3, "h");
        Near(40, s.TopLeft, 3, "radius");
    }

    [Fact]
    public void ASelectedTabRoundOnOneEndKeepsEachCornersRadius()
    {
        // the dark "Upcoming" tab: round on the left, straight where the next tab begins
        var px = Screen(g =>
        {
            using var bar = Rounded(100, 100, 600, 70, 35, 35, 35, 35);
            g.FillPath(Brushes.White, bar);
            using var tab = Rounded(100, 100, 240, 70, 35, 0, 0, 35);
            g.FillPath(new SolidBrush(Color.FromArgb(59, 67, 80)), tab);
        });
        var s = Find(px, new Area(100, 103, 240, 64));
        Near(35, s.TopLeft, 3, "top left"); Near(35, s.BottomLeft, 3, "bottom left");
        Near(0, s.TopRight, 2, "top right"); Near(0, s.BottomRight, 2, "bottom right");
    }

    [Fact]
    public void TheBackButtonCutByTheScreensCornerIsACircle()
    {
        // a dark circle around the top left corner: only its quarter is on the screen
        var px = Screen(g => g.FillEllipse(new SolidBrush(Color.FromArgb(55, 63, 80)), -130, -130, 260, 260));
        var s = Find(px, new Area(0, 0, 120, 120));
        Near(130, s.TopLeft, 3, "radius");
        Near(-130, s.X, 4, "x"); Near(260, s.W, 6, "w");
    }

    [Fact]
    public void APictureInsideACardTheEdgesCannotSeeIsNoButton()
    {
        // a pale card (barely different from the page) with a dark drawing in it: the drawing covers too little
        var px = Screen(g =>
        {
            using var card = Rounded(100, 100, 260, 260, 12, 12, 12, 12);
            g.FillPath(new SolidBrush(Color.FromArgb(236, 238, 241)), card);
            g.FillEllipse(Brushes.Black, 190, 190, 80, 80);
        });
        Assert.Null(ShapeFinder.Find(px, W * 4, W, H, new Area(100, 100, 260, 260)));
    }

    [Fact]
    public void AWordOnThePageHasNoOutline()
    {
        var px = Screen(g => g.DrawString("Forgot password?", new Font("Segoe UI", 18), Brushes.DimGray, 200, 200));
        Assert.Null(ShapeFinder.Find(px, W * 4, W, H, new Area(195, 195, 260, 40)));
    }

    /// <summary>The real buttons of the reference screenshots (only on the developer's PC: not in git).</summary>
    [Fact]
    public void RealButtonsHaveTheirOutlines()
    {
        var dir = Path.Combine(Root() ?? "", "screenshots", "menus");
        if (!Directory.Exists(dir)) return;
        var cases = new (string File, Area Area, int Radius)[]
        {
            ("25-settings.jpg", new Area(1578, 964, 285, 82), 40),     // Save: a yellow pill
            ("25-settings.jpg", new Area(1246, 964, 286, 82), 38),     // Cancel: an outlined pill
            ("00-start.jpg", new Area(705, 285, 293, 309), 21),        // the Workout tile on the home screen
            ("13c-pause.jpg", new Area(1395, 850, 423, 80), 40),       // Resume Ride
        };
        foreach (var (file, area, radius) in cases)
        {
            using var src = new Bitmap(Path.Combine(dir, file));
            using var bmp = new Bitmap(src, new Size(1920, 1080));
            var data = bmp.LockBits(new Rectangle(0, 0, 1920, 1080), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var px = new byte[1920 * 1080 * 4];
            for (int y = 0; y < 1080; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * 1920 * 4, 1920 * 4);
            bmp.UnlockBits(data);
            var s = ShapeFinder.Find(px, 1920 * 4, 1920, 1080, area);
            Assert.True(s is not null, $"{file} {area}: no outline");
            Near(radius, s!.Value.TopLeft, 3, $"{file} {area} radius");
            Near(area.Cx, s.Value.X + s.Value.W / 2, 6, $"{file} {area} middle");
        }
    }

    static string? Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "TrainerBridge.sln"))) return d.FullName;
        return null;
    }
}
