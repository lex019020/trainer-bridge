namespace TrainerBridge.Core;

public enum TurnDirection { Left, Straight, Right }

/// <summary>A direction tile MyWhoosh shows before a junction, in screen pixels: centre and size of its coloured fill.</summary>
public sealed record JunctionTile(int X, int Y, TurnDirection Direction, bool Selected, int Size)
{
    /// <summary>Where a button badge sits: across the tile's top edge (frame at ~0.57 size above the centre),
    /// kept clear of the area where the arrow is looked for (±0.32 size).</summary>
    public (int X, int Y, int Diameter) Badge => (X, Y - (int)(0.62 * Size), Math.Max(26, (int)(0.38 * Size)));
}

/// <summary>
/// Finds MyWhoosh's junction tiles on a screenshot. MyWhoosh shows 2–3 square tiles low in the middle of the screen:
/// the chosen one is blue-violet with a white frame, the others grey; each has a white arrow (↑, ↱ or ↰).
/// Choosing a direction is only possible by clicking a tile (no key, OpenBikeControl button or Link message does it).
/// Tuned on MyWhoosh 6.3 at 1920×1080: blue fill ~110 px, tile pitch ~235 px.
/// </summary>
public static class JunctionDetector
{
    /// <summary>
    /// Part of the screen where the tiles appear (fractions of width and height). In a free ride the blue fill sits at
    /// ~750–860 (1080 high); in a workout the power graph pushes the tiles up to ~568–678.
    /// </summary>
    public static (int X, int Y, int Width, int Height) Band(int screenW, int screenH)
    {
        int x0 = (int)(screenW * 0.25), x1 = (int)(screenW * 0.75), y0 = (int)(screenH * 0.47), y1 = (int)(screenH * 0.92);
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

        // 1. The selected tile: a solid square of blue-violet fill. The same colour is used by the wide
        //    "You are diverting from original route" banner just above the tiles, so look for a square blob.
        if (SelectedTile(img, bx0, by0, bx1, by1, screenH) is not (int cx, int cy, double size)) return [];

        // 2. Arrows at the tile positions left and right of it.
        var tiles = new List<JunctionTile>();
        for (int k = -2; k <= 2; k++)
        {
            int wx = (int)Math.Round(cx + k * PitchPerSize * size);
            if (Arrow(img, wx, cy, size, bx0, by0, bx1, by1) is { } a)
                tiles.Add(new JunctionTile(k == 0 ? cx : a.X, cy, a.Direction, k == 0, (int)Math.Round(size)));
        }
        return tiles.Any(t => t.Selected) && tiles.Count >= 2 ? tiles : [];
    }

    static bool IsTileBlue(int r, int g, int b) => b > 170 && b - r > 90 && b - g > 100;

    /// <summary>
    /// Centre and size of the largest square, solidly filled blob of tile blue in the band (sampled every 2 px),
    /// or null. Connected blobs are found by flood fill on the sample grid.
    /// </summary>
    static (int X, int Y, double Size)? SelectedTile(in Img img, int bx0, int by0, int bx1, int by1, int screenH)
    {
        const int step = 2;
        int gw = (bx1 - bx0) / step, gh = (by1 - by0) / step;
        var mask = new bool[gw * gh];
        for (int gy = 0; gy < gh; gy++)
            for (int gx = 0; gx < gw; gx++)
            {
                var (r, g, b) = img[bx0 + gx * step, by0 + gy * step];
                mask[gy * gw + gx] = IsTileBlue(r, g, b);
            }
        double minSize = screenH * 0.07, maxSize = screenH * 0.14;
        (int X, int Y, double Size)? best = null;
        int bestCount = 0;
        var queue = new int[gw * gh];
        for (int start = 0; start < mask.Length; start++)
        {
            if (!mask[start]) continue;
            mask[start] = false;
            int head = 0, tail = 0, count = 0;
            int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
            queue[tail++] = start;
            while (head < tail)
            {
                int i = queue[head++], x = i % gw, y = i / gw;
                count++;
                if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (x > 0 && mask[i - 1]) { mask[i - 1] = false; queue[tail++] = i - 1; }
                if (x < gw - 1 && mask[i + 1]) { mask[i + 1] = false; queue[tail++] = i + 1; }
                if (y > 0 && mask[i - gw]) { mask[i - gw] = false; queue[tail++] = i - gw; }
                if (y < gh - 1 && mask[i + gw]) { mask[i + gw] = false; queue[tail++] = i + gw; }
            }
            double w = (maxX - minX + 1) * step, h = (maxY - minY + 1) * step, size = (w + h) / 2;
            double fill = count / (double)((maxX - minX + 1) * (maxY - minY + 1));
            if (w < minSize || w > maxSize || h < minSize || h > maxSize || Math.Abs(w - h) > 0.25 * size || fill < 0.6) continue;
            if (count <= bestCount) continue;
            bestCount = count;
            best = (bx0 + (minX + maxX) * step / 2, by0 + (minY + maxY) * step / 2, size);
        }
        return best;
    }

    /// <summary>The white arrow inside the tile centred near (wx, cy), or null if there is none.</summary>
    static (int X, TurnDirection Direction)? Arrow(in Img img, int wx, int cy, double size, int bx0, int by0, int bx1, int by1)
    {
        int half = (int)(0.45 * size), halfY = (int)(0.32 * size); // arrows are ~0.36 size tall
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
