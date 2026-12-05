using System.Drawing.Drawing2D;

namespace TrainerBridge.Ui;

/// <summary>Drawing pieces shared by the windows over the game (gear window, hints, frame) and the setup's controls.</summary>
static class Draw
{
    /// <summary>
    /// A rectangle with round corners of <paramref name="radius"/>: a corner's diameter at most the rectangle's smaller
    /// side (a pill or a circle then) and at least 1 px (GDI+ takes no empty arc).
    /// </summary>
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float k = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height))) / 2;
        return Rounded(r.X, r.Y, r.Right, r.Bottom, k, k, k, k);
    }

    /// <summary>
    /// The rectangle from (<paramref name="left"/>, <paramref name="top"/>) to (<paramref name="right"/>,
    /// <paramref name="bottom"/>) with each corner's own radius, clockwise from the top left (the caller keeps them
    /// within half the smaller side); a corner under half a pixel is sharp.
    /// </summary>
    public static GraphicsPath Rounded(float left, float top, float right, float bottom, float tl, float tr, float br, float bl)
    {
        var p = new GraphicsPath();
        Corner(p, left, top, tl, 180);
        Corner(p, right - 2 * tr, top, tr, 270);
        Corner(p, right - 2 * br, bottom - 2 * br, br, 0);
        Corner(p, left, bottom - 2 * bl, bl, 90);
        p.CloseFigure();
        return p;

        static void Corner(GraphicsPath path, float x, float y, float radius, float start)
        {
            if (radius < 0.5f)
            {
                // a sharp corner: the point itself (x, y is the corner's box, its size 2r = 0)
                path.AddLine(x, y, x, y);
                return;
            }
            path.AddArc(x, y, 2 * radius, 2 * radius, start, 90);
        }
    }

    /// <summary><paramref name="a"/> blended towards <paramref name="b"/> by <paramref name="t"/> (0: a, 1: b), opaque.</summary>
    public static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>A light colour (white, yellow, a light green or grey): text on it is drawn dark.</summary>
    public static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255 > 0.62;

    /// <summary>A tick (done, found) around (<paramref name="cx"/>, <paramref name="cy"/>) in a circle 20 <paramref name="u"/> wide.</summary>
    public static void Tick(Graphics g, Pen pen, float cx, float cy, float u) =>
        g.DrawLines(pen, [new PointF(cx - 4.5f * u, cy + 0.2f * u), new PointF(cx - 1.2f * u, cy + 3.4f * u), new PointF(cx + 4.8f * u, cy - 3.6f * u)]);

    /// <summary>
    /// A Click button's badge in the square <paramref name="box"/>: a disc of <paramref name="fill"/> (<paramref name="inset"/>
    /// inside the square), an optional <paramref name="ring"/> just inside its edge, and the letter centred, moved down by
    /// <paramref name="dy"/>: <paramref name="dark"/> on a light fill, <paramref name="light"/> on the others.
    /// </summary>
    public static void Badge(Graphics g, RectangleF box, float inset, Color fill, Pen? ring, string letter, Font font, float dy,
        Color dark, Color light, StringFormat center)
    {
        using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, box.X + inset, box.Y + inset, box.Width - 2 * inset, box.Height - 2 * inset);
        if (ring is not null)
        {
            float r = ring.Width / 2 + 0.5f;
            g.DrawEllipse(ring, box.X + r, box.Y + r, box.Width - 2 * r, box.Height - 2 * r);
        }
        using var text = new SolidBrush(IsLight(fill) ? dark : light);
        g.DrawString(letter, font, text, new RectangleF(box.X, box.Y + dy, box.Width, box.Height), center);
    }
}
