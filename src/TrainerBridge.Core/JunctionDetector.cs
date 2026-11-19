namespace TrainerBridge.Core;

public enum TurnDirection { Left, Straight, Right }

/// <summary>A direction tile MyWhoosh shows before a junction, in screen pixels.</summary>
public sealed record JunctionTile(int X, int Y, TurnDirection Direction, bool Selected);

/// <summary>
/// Finds MyWhoosh's junction tiles on a screenshot. MyWhoosh shows 2–3 square tiles low in the middle of the screen:
/// the chosen one is blue-violet with a white frame, the others grey; each has a white arrow (↑, ↱ or ↰).
/// Choosing a direction is only possible by clicking a tile (no key, OpenBikeControl button or Link message does it).
/// Tuned on MyWhoosh 6.3 at 1920×1080: blue fill ~110 px, tile pitch ~235 px.
/// </summary>
public static class JunctionDetector
{
    /// <summary>Part of the screen where the tiles appear (fractions of width and height).</summary>
    public static (int X, int Y, int Width, int Height) Band(int screenW, int screenH)
    {
        int x0 = (int)(screenW * 0.25), x1 = (int)(screenW * 0.75), y0 = (int)(screenH * 0.55), y1 = (int)(screenH * 0.92);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    const double PitchPerSize = 2.13;

    /// <summary>
    /// Tiles found in a 32-bit BGRA image of a screen region whose top-left corner is at (<paramref name="originX"/>,
    /// <paramref name="originY"/>) on a screen of <paramref name="screenW"/>×<paramref name="screenH"/>.
    /// Empty when no tiles are shown. Coordinates are screen pixels; the list is ordered left to right.
    /// </summary>
    public static IReadOnlyList<JunctionTile> Detect(ReadOnlySpan<byte> bgra, int width, int height, int stride,
        int originX, int originY, int screenW, int screenH)
    {
        var img = new Img(bgra, width, height, stride, originX, originY);
        var band = Band(screenW, screenH);
        int bx0 = Math.Max(band.X, originX), by0 = Math.Max(band.Y, originY);
        int bx1 = Math.Min(band.X + band.Width, originX + width), by1 = Math.Min(band.Y + band.Height, originY + height);
        if (bx1 - bx0 < 10 || by1 - by0 < 10) return [];

        // 1. The selected tile: blue-violet fill.
        var xs = new List<int>(); var ys = new List<int>();
        for (int y = by0; y < by1; y += 2)
            for (int x = bx0; x < bx1; x += 2)
            {
                var (r, g, b) = img[x, y];
                if (b > 170 && b - r > 90 && b - g > 100) { xs.Add(x); ys.Add(y); }
            }
        double minSize = screenH * 0.07, maxSize = screenH * 0.14;
        if (xs.Count < minSize * minSize / 4 * 0.6) return [];
        xs.Sort(); ys.Sort();
        int cut = xs.Count / 50;
        int sx0 = xs[cut], sx1 = xs[^(cut + 1)], sy0 = ys[cut], sy1 = ys[^(cut + 1)];
        double w = sx1 - sx0, h = sy1 - sy0, size = (w + h) / 2;
        if (w < minSize || w > maxSize || h < minSize || h > maxSize || Math.Abs(w - h) > 0.25 * size) return [];
        int cx = (sx0 + sx1) / 2, cy = (sy0 + sy1) / 2;

        // 2. Arrows at the tile positions left and right of it.
        var tiles = new List<JunctionTile>();
        for (int k = -2; k <= 2; k++)
        {
            int wx = (int)Math.Round(cx + k * PitchPerSize * size);
            if (Arrow(img, wx, cy, size, bx0, by0, bx1, by1) is { } a)
                tiles.Add(new JunctionTile(a.X, cy, a.Direction, k == 0));
        }
        return tiles.Any(t => t.Selected) && tiles.Count >= 2 ? tiles : [];
    }

    /// <summary>The white arrow inside the tile centred near (wx, cy), or null if there is none.</summary>
    static (int X, TurnDirection Direction)? Arrow(in Img img, int wx, int cy, double size, int bx0, int by0, int bx1, int by1)
    {
        int half = (int)(0.45 * size), halfY = (int)(0.40 * size);
        int x0 = Math.Max(bx0, wx - half), x1 = Math.Min(bx1, wx + half), y0 = Math.Max(by0, cy - halfY), y1 = Math.Min(by1, cy + halfY);
        if (x1 - x0 < half || y1 - y0 < halfY) return null;
        int n = 0, minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        long upSum = 0, loSum = 0; int upN = 0, loN = 0;
        int upLimit = cy - (int)(0.05 * size), loLimit = cy + (int)(0.05 * size);
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var (r, g, b) = img[x, y];
                int mn = Math.Min(r, Math.Min(g, b)), mx = Math.Max(r, Math.Max(g, b));
                if (mn <= 225 || mx - mn >= 30) continue;
                n++;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                if (y < upLimit) { upSum += x; upN++; } else if (y > loLimit) { loSum += x; loN++; }
            }
        double s2 = size * size;
        if (n < 0.012 * s2 || n > 0.06 * s2 || upN == 0 || loN == 0) return null;
        double bw = maxX - minX, bh = maxY - minY;
        if (bw < 0.12 * size || bw > 0.5 * size || bh < 0.25 * size || bh > 0.5 * size) return null;
        double dx = ((double)upSum / upN - (double)loSum / loN) / size;
        var dir = dx > 0.1 ? TurnDirection.Right : dx < -0.1 ? TurnDirection.Left : TurnDirection.Straight;
        return ((minX + maxX) / 2, dir);
    }

    readonly ref struct Img
    {
        readonly ReadOnlySpan<byte> _p;
        readonly int _w, _h, _stride, _ox, _oy;

        public Img(ReadOnlySpan<byte> bgra, int width, int height, int stride, int originX, int originY)
        {
            _p = bgra; _w = width; _h = height; _stride = stride; _ox = originX; _oy = originY;
        }

        public (int R, int G, int B) this[int screenX, int screenY]
        {
            get
            {
                int x = screenX - _ox, y = screenY - _oy;
                if ((uint)x >= (uint)_w || (uint)y >= (uint)_h) return (0, 0, 0);
                int i = y * _stride + x * 4;
                return (_p[i + 2], _p[i + 1], _p[i]);
            }
        }
    }
}
