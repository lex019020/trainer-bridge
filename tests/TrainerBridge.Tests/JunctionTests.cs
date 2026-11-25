using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>Crops of real MyWhoosh 6.3 screenshots (1920×1080): x 480–1440 from y 594 (free rides) or y 486 (the workout one).</summary>
public class JunctionTests
{
    static IReadOnlyList<JunctionTile> Detect(string file, bool withBadges = false)
    {
        using var bmp = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Data", file));
        int ox = 480, oy = file.Contains("workout") ? 486 : 594;
        if (withBadges) DrawBadges(bmp, Detect(file), ox, oy);
        return Detect(bmp, ox, oy);
    }

    /// <summary>What the bridge draws over the tiles: a disc in the button colour with a white ring and letter on each top edge.</summary>
    static void DrawBadges(Bitmap bmp, IReadOnlyList<JunctionTile> tiles, int ox, int oy)
    {
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var ring = new Pen(Color.White, 2.5f);
        using var font = new Font("Segoe UI Semibold", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        var colors = new BridgeConfig().ClickButtonColors.Values.Select(ColorTranslator.FromHtml).ToArray();
        int n = 0;
        foreach (var t in tiles)
        {
            var (x, y, d) = t.Badge;
            var r = new Rectangle(x - d / 2 - ox, y - d / 2 - oy, d, d);
            using var fill = new SolidBrush(colors[n++ % colors.Length]);
            g.FillEllipse(fill, r);
            g.DrawEllipse(ring, r);
            g.DrawString("A", font, Brushes.White, r.X + d / 4, r.Y + d / 6);
        }
    }

    static IReadOnlyList<JunctionTile> Detect(Bitmap bmp, int ox, int oy)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return JunctionDetector.Detect(bytes, bmp.Width, bmp.Height, data.Stride, ox, oy, 1920, 1080);
        }
        finally { bmp.UnlockBits(data); }
    }

    [Fact]
    public void StraightSelectedAndRight()
    {
        var t = Detect("junction-straight-right.jpg");
        Assert.Equal(2, t.Count);
        Assert.Equal((TurnDirection.Straight, true), (t[0].Direction, t[0].Selected));
        Assert.Equal((TurnDirection.Right, false), (t[1].Direction, t[1].Selected));
        Assert.InRange(t[0].X, 820, 865);
        Assert.InRange(t[1].X, 1050, 1105);
        Assert.InRange(t[0].Y, 790, 820);
    }

    [Fact]
    public void LeftSelectedAndStraight()
    {
        var t = Detect("junction-left-straight.jpg");
        Assert.Equal([TurnDirection.Left, TurnDirection.Straight], t.Select(x => x.Direction));
        Assert.True(t[0].Selected);
    }

    [Theory]
    [InlineData("junction-snow.jpg")]
    [InlineData("junction-snow2.jpg")]
    public void SnowNextToTheTilesIsNotATile(string file)
    {
        var t = Detect(file);
        Assert.Equal([TurnDirection.Straight, TurnDirection.Right], t.Select(x => x.Direction));
    }

    [Fact]
    public void NoTilesWithoutAJunction() => Assert.Empty(Detect("no-junction.jpg"));

    /// <summary>In a workout the power graph at the bottom pushes the tiles up (their tops were cut off by the old band).</summary>
    [Fact]
    public void TilesSitHigherInAWorkout()
    {
        var t = Detect("junction-workout-high.jpg");
        Assert.Equal([(TurnDirection.Left, false), (TurnDirection.Right, true)], t.Select(x => (x.Direction, x.Selected)));
        Assert.InRange(t[1].X, 1060, 1110);
        Assert.InRange(t[1].Y, 600, 645);
    }

    [Fact]
    public void LeftSelectedAndRight()
    {
        var t = Detect("junction-left-right.jpg");
        Assert.Equal([(TurnDirection.Left, true), (TurnDirection.Right, false)], t.Select(x => (x.Direction, x.Selected)));
    }

    /// <summary>After clicking "right" MyWhoosh shows a wide banner in the same blue just above the tiles.</summary>
    [Fact]
    public void TheDivertingBannerIsNotTheSelectedTile()
    {
        var t = Detect("junction-banner-right-chosen.jpg");
        Assert.Equal([(TurnDirection.Left, false), (TurnDirection.Right, true)], t.Select(x => (x.Direction, x.Selected)));
        Assert.InRange(t[1].X, 1060, 1110);
    }

    [Theory]
    [InlineData("junction-straight-right.jpg")]
    [InlineData("junction-left-straight.jpg")]
    [InlineData("junction-snow.jpg")]
    public void OurBadgesDoNotChangeWhatIsFound(string file)
    {
        var plain = Detect(file);
        var withBadges = Detect(file, withBadges: true);
        Assert.Equal(plain.Select(t => (t.Direction, t.Selected)), withBadges.Select(t => (t.Direction, t.Selected)));
        for (int i = 0; i < plain.Count; i++) Assert.InRange(withBadges[i].X - plain[i].X, -3, 3);
        // the badge sits on the tile's top edge, above the arrow
        Assert.InRange(plain[0].Badge.Y, 730, 750);
    }
}
