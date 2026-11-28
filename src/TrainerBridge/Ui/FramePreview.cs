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
