using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TrainerBridge.Core;
using TrainerBridge.Core.Menus;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Ui;

/// <summary>
/// Developer tool: "frames-preview shot.jpg out.png" recognises a MyWhoosh screenshot and draws the menu frame around
/// every item of it, as the bridge would (the real outline where one is found, the item's area otherwise).
/// </summary>
static class FramePreview
{
    public static int Run(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("usage: frames-preview <screenshot> <out.png>"); return 2; }
        using var src = new Bitmap(args[0]);
        using var bmp = new Bitmap(MenuScreens.Width, MenuScreens.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, bmp.Width, bmp.Height);
        var screen = new BitmapScreen(bmp);
        var nav = new MenuNavigator(screen, new NoPointer(), new MyWhooshInFront(), obcConnected: () => false);
        if (nav.Recognize() is not { } s) { Console.WriteLine("screen: unknown"); return 1; }
        var color = ColorTranslator.FromHtml("#3DDC84");
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            foreach (var t in s.Targets)
            {
                var a = s.OnScreen(t);
                var shape = s.Pixels?.ShapeOf(a);
                var sh = shape ?? ScreenHints.FallbackShape(a);
                FrameForm.DrawRing(g, new RectangleF(sh.X, sh.Y, sh.W, sh.H), sh.TopLeft, sh.TopRight, sh.BottomRight, sh.BottomLeft, 1f,
                    shape is null ? Color.Orange : color);
                Console.WriteLine($"{t.Name}: {(shape is null ? $"area {a.X},{a.Y} {a.W}x{a.H}" : shape.ToString())}");
            }
        }
        bmp.Save(args[1], ImageFormat.Png);
        Console.WriteLine($"screen: {s.Screen.Name} -> {args[1]}");
        return 0;
    }

    /// <summary>
    /// Developer tool: "hints-preview shot.jpg out.png [left] [flat] [ahead] [at=X,Y]" draws the hints the bridge would
    /// show over a MyWhoosh screenshot (a menu's frame, badges and legend, or the junction tiles' badges), stretched to
    /// the main screen. left: the left Click in use; flat: workouts start in FLAT; ahead: a workout starts from here (the
    /// start switch); at: where a crop goes on the 1920×1080 screen (the junction tests' crops: at=480,594).
    /// </summary>
    public static int Hints(string[] args)
    {
        if (args.Length < 2) { Console.WriteLine("usage: hints-preview <screenshot> <out.png> [left] [flat] [ahead] [at=X,Y]"); return 2; }
        var opts = args.Skip(2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var at = opts.FirstOrDefault(o => o.StartsWith("at=", StringComparison.OrdinalIgnoreCase))?[3..].Split(',').Select(int.Parse).ToArray();
        using var src = new Bitmap(args[0]);
        using var full = new Bitmap(MenuScreens.Width, MenuScreens.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
        {
            g.Clear(Color.Black);
            if (at is [var x, var y]) g.DrawImage(src, x, y, src.Width, src.Height);
            else g.DrawImage(src, 0, 0, full.Width, full.Height);
        }
        var bounds = Screen.PrimaryScreen!.Bounds;
        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(full, 0, 0, bmp.Width, bmp.Height);
        }
        var screen = new BitmapScreen(bmp);
        var menu = new MenuNavigator(screen, new NoPointer(), new MyWhooshInFront(), obcConnected: () => false).Recognize();
        IReadOnlyList<JunctionTile> tiles = menu is { Screen.IsMenu: true } ? [] : new JunctionChooser(screen, new NoPointer(), new MyWhooshInFront(), 0).Find();
        using var hints = new ScreenHints(new BridgeConfig())
        {
            LeftInUse = () => opts.Contains("left"),
            WorkoutStart = () => opts.Contains("flat") ? RideMode.Flat : RideMode.Erg,
        };
        hints.Show(new ScreenState(menu, tiles, true, DateTime.UtcNow) { WorkoutAhead = opts.Contains("ahead") });
        Application.DoEvents();
        using var shot = hints.Composite(bmp);
        shot.Save(args[1], ImageFormat.Png);
        Console.WriteLine($"screen: {menu?.Screen.Name ?? "unknown"}, tiles: {(tiles.Count == 0 ? "none" : JunctionChooser.List(tiles))} -> {args[1]}");
        return 0;
    }

    sealed class BitmapScreen : IScreen
    {
        readonly byte[] _px;
        readonly int _w, _h;
        public BitmapScreen(Bitmap bmp)
        {
            (_w, _h) = (bmp.Width, bmp.Height);
            var data = bmp.LockBits(new Rectangle(0, 0, _w, _h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            _px = new byte[_w * _h * 4];
            for (int y = 0; y < _h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, _px, y * _w * 4, _w * 4);
            bmp.UnlockBits(data);
        }
        public (int Width, int Height) Size => (_w, _h);
        public byte[] Capture(int x, int y, int width, int height, out int stride)
        {
            stride = width * 4;
            var r = new byte[stride * height];
            for (int row = 0; row < height; row++)
                Buffer.BlockCopy(_px, ((y + row) * _w + x) * 4, r, row * stride, stride);
            return r;
        }
        public string SaveJpeg(string dir, string tag) => "";
    }

    sealed class NoPointer : IPointer
    {
        public void Click(int x, int y) { }
        public void Wheel(int x, int y, int notches, bool horizontal = false) { }
        public void Drag(int x1, int y1, int x2, int y2, int ms = 300) { }
    }

    sealed class MyWhooshInFront : IForegroundApp
    {
        public string ProcessName => "MyWhoosh";
    }
}
