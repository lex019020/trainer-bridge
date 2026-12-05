using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace TrainerBridge.Ui;

/// <summary>
/// The logo, "two wheels, one bridge": the trainer's flywheel and the app as two wheels joined by an arch, white on a
/// green rounded square. Drawn here at each size (thicker lines when small, as an icon file would), so the exe's
/// app.ico, the windows' and the tray's icons and the README's picture all come from this one drawing
/// (<c>TrainerBridge.exe make-icon</c> writes the files).
/// </summary>
static class AppIcon
{
    public static readonly int[] IcoSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

    static Icon? _icon;

    /// <summary>The icon with all its sizes (windows take the ones they need).</summary>
    public static Icon Icon
    {
        get
        {
            if (_icon is not null) return _icon;
            using var ms = new MemoryStream(Ico(IcoSizes.Where(s => s <= 64).ToArray()));
            return _icon = new Icon(ms);
        }
    }

    /// <summary>The icon at the size closest to <paramref name="px"/> (the tray: the system's small icon size).</summary>
    public static Icon At(int px) => new(Icon, new Size(px, px));

    /// <summary>Draws the logo in a square of <paramref name="px"/> pixels.</summary>
    public static void Draw(Graphics g, int px)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float k = px / 64f;
        // small sizes: a brighter flat green and bolder strokes; large: a soft top-to-bottom gradient
        bool small = px <= 24, mid = px <= 40;
        var square = new RectangleF(2 * k, 2 * k, 60 * k, 60 * k);
        using (var path = Ui.Draw.Rounded(square, 15 * k))   // (Ui.Draw: Draw alone is this method)
        {
            if (mid)
            {
                using var flat = new SolidBrush(small ? Color.FromArgb(31, 170, 85) : Color.FromArgb(21, 154, 77));
                g.FillPath(flat, path);
            }
            else
            {
                using var grad = new LinearGradientBrush(new PointF(0, square.Top), new PointF(0, square.Bottom),
                    Color.FromArgb(34, 179, 94), Color.FromArgb(14, 122, 59));
                g.FillPath(grad, path);
            }
        }
        float w = (small ? 7f : mid ? 5.6f : 5f) * k, r = (small ? 8f : 8.5f) * k;
        float lx = (small ? 18 : 19) * k, rx = (small ? 46 : 45) * k, cy = (small ? 41 : 40) * k;
        using var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawEllipse(pen, lx - r, cy - r, 2 * r, 2 * r);
        g.DrawEllipse(pen, rx - r, cy - r, 2 * r, 2 * r);
        float top = cy - r;
        float rise = (small ? 19 : 16.5f) * k;
        g.DrawBezier(pen, lx, top, lx + 3 * k, top - rise, rx - 3 * k, top - rise, rx, top);
    }

    public static Bitmap Bitmap(int px)
    {
        var bmp = new Bitmap(px, px, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, px);
        return bmp;
    }

    /// <summary>
    /// An .ico file: each size up to 96 px as a 32-bit bitmap with alpha (what every reader takes), the larger ones as PNG
    /// (as Windows' own icons do: much smaller).
    /// </summary>
    public static byte[] Ico(IReadOnlyList<int> sizes)
    {
        var images = sizes.Select(s =>
        {
            using var bmp = Bitmap(s);
            if (s <= 96) return (Size: s, Data: Dib(bmp));
            using var png = new MemoryStream();
            bmp.Save(png, ImageFormat.Png);
            return (Size: s, Data: png.ToArray());
        }).ToList();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((short)0);               // reserved
        w.Write((short)1);               // icon
        w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, data) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);            // no palette
            w.Write((byte)0);
            w.Write((short)1);           // planes
            w.Write((short)32);          // bits per pixel
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>An icon image as a DIB: the header (height doubled for the mask), BGRA rows bottom-up, an empty AND mask.</summary>
    static byte[] Dib(Bitmap bmp)
    {
        int s = bmp.Width;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(s * s * 4); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        var data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[s * 4];
            for (int y = s - 1; y >= 0; y--)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                w.Write(row);
            }
        }
        finally { bmp.UnlockBits(data); }
        w.Write(new byte[(s + 31) / 32 * 4 * s]);
        w.Flush();
        return ms.ToArray();
    }
}
