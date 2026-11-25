using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Tests;

/// <summary>The junction logic through the platform interfaces, with a fake screen showing real MyWhoosh shots.</summary>
public class JunctionChooserTests
{
    /// <summary>A 1920×1080 screen whose tile band shows a fixture; the next fixture appears after a click.</summary>
    sealed class FakeScreen : IScreen
    {
        const int W = 1920, H = 1080;
        readonly Queue<byte[]> _frames = new();
        byte[] _now;

        public FakeScreen(params string[] files)
        {
            foreach (var f in files) _frames.Enqueue(Frame(f));
            _now = _frames.Dequeue();
        }

        public void Next() { if (_frames.Count > 0) _now = _frames.Dequeue(); }

        public (int Width, int Height) Size => (W, H);

        public byte[] Capture(int x, int y, int width, int height, out int stride)
        {
            stride = width * 4;
            var r = new byte[stride * height];
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(_now, ((y + row) * W + x) * 4, r, row * stride, stride);
            return r;
        }

        public string SaveJpeg(string dir, string tag) => throw new NotSupportedException();

        static byte[] Frame(string file)
        {
            var screen = new byte[W * H * 4];
            if (file.Length == 0) return screen;
            using var bmp = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Data", file));
            // the fixtures are crops at x 480 from y 594 (free rides) or y 486 (the workout one)
            (int X, int Y) band = (480, file.Contains("workout") ? 486 : 594);
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[bmp.Width * 4];
                for (int y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    Buffer.BlockCopy(row, 0, screen, ((band.Y + y) * W + band.X) * 4, row.Length);
                }
            }
            finally { bmp.UnlockBits(data); }
            return screen;
        }
    }

    sealed class FakePointer(FakeScreen screen) : IPointer
    {
        public List<(int X, int Y)> Clicks { get; } = [];
        public void Click(int x, int y) { Clicks.Add((x, y)); screen.Next(); }
        public void Wheel(int x, int y, int notches, bool horizontal = false) { }
        public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { }
    }

    sealed class FakeForeground(string name) : IForegroundApp { public string ProcessName => name; }

    static (JunctionChooser Chooser, FakePointer Pointer) Make(string front, params string[] frames)
    {
        var screen = new FakeScreen(frames);
        var pointer = new FakePointer(screen);
        return (new JunctionChooser(screen, pointer, new FakeForeground(front), verifyDelayMs: 0), pointer);
    }

    [Fact]
    public void ClicksTheWantedTileAndConfirmsIt()
    {
        // the real ride: "left" was chosen, A clicked "right", MyWhoosh showed its banner and "right" became chosen
        var (chooser, pointer) = Make("MyWhoosh", "junction-left-right.jpg", "junction-banner-right-chosen.jpg");
        var (shown, result) = chooser.Choose(TurnDirection.Right);
        Assert.True(shown);
        var click = Assert.Single(pointer.Clicks);
        Assert.InRange(click.X, 1060, 1110);
        Assert.InRange(click.Y, 790, 820);
        Assert.Contains("-> chosen", result);
    }

    [Fact]
    public void NoClickWhenTheDirectionIsAlreadyChosenOrMissing()
    {
        var (chooser, pointer) = Make("MyWhoosh", "junction-straight-right.jpg");
        Assert.Contains("already chosen", chooser.Choose(TurnDirection.Straight).Result);
        Assert.Contains("no Left here", chooser.Choose(TurnDirection.Left).Result);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void OnlyClicksIntoMyWhoosh()
    {
        var (chooser, pointer) = Make("explorer", "junction-straight-right.jpg");
        var (shown, result) = chooser.Choose(TurnDirection.Right);
        Assert.True(shown);
        Assert.Contains("explorer is in front", result);
        Assert.Empty(pointer.Clicks);
    }

    [Fact]
    public void WithoutTilesTheButtonIsFreeForSomethingElse()
    {
        var (chooser, pointer) = Make("MyWhoosh", "no-junction.jpg");
        Assert.False(chooser.Choose(TurnDirection.Left).TilesShown);
        Assert.Equal("none", chooser.Describe());
        Assert.Empty(pointer.Clicks);
    }
}
