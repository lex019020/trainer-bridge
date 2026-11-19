using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;

namespace TrainerBridge.Tests;

/// <summary>Crops of real MyWhoosh 6.3 screenshots (1920×1080), cut to <see cref="JunctionDetector.Band"/>.</summary>
public class JunctionTests
{
    static IReadOnlyList<JunctionTile> Detect(string file)
    {
        using var bmp = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Data", file));
        var band = JunctionDetector.Band(1920, 1080);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return JunctionDetector.Detect(bytes, bmp.Width, bmp.Height, data.Stride, band.X, band.Y, 1920, 1080);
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
}
