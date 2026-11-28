namespace TrainerBridge.Core.Menus;

/// <summary>
/// A button's outline on the screen, in screen pixels: its rectangle and the radius of each corner (top left, top
/// right, bottom right, bottom left: a selected tab is round on one end only).
/// </summary>
public readonly record struct Shape(int X, int Y, int W, int H, int TopLeft, int TopRight, int BottomRight, int BottomLeft)
{
    public Shape(int x, int y, int w, int h, int radius) : this(x, y, w, h, radius, radius, radius, radius) { }
    public int Right => X + W;
    public int Bottom => Y + H;
    public int MaxRadius => Math.Max(Math.Max(TopLeft, TopRight), Math.Max(BottomRight, BottomLeft));
    public Shape Offset(int dx, int dy) => this with { X = X + dx, Y = Y + dy };
    public override string ToString() => $"{X},{Y} {W}x{H} r {TopLeft}/{TopRight}/{BottomRight}/{BottomLeft}";
}

/// <summary>
/// Finds the real outline of a button around a target's area in a screen capture, so that the frame can follow it
/// exactly. MyWhoosh draws pills, rounded cards, circles and outlined buttons with crisp edges on backgrounds that
/// are plain or change smoothly (gradients): the background is flooded from the window's border across everything
/// without a sharp colour step, and the button is what the flood cannot reach around the target's middle (text and
/// pictures inside it included). The corner radius is the quarter circle that best fits how far each corner's rows and columns start in.
/// Null when the button has no closed edge (a word on the background, a dashed border, a white card told apart only
/// by its shadow) or is part of something bigger: the target's area is used then.
/// </summary>
public static class ShapeFinder
{
    /// <summary>A sharp edge: the colour changes this much (max over channels) across two pixels.</summary>
    const int Edge = 22;

    /// <param name="px">BGRA pixels of the whole screen.</param>
    /// <param name="a">The target's area in screen pixels.</param>
    public static Shape? Find(byte[] px, int stride, int width, int height, Area a)
    {
        if (a.W < 8 || a.H < 8) return null;
        int m = Math.Clamp(Math.Min(a.W, a.H) / 2, 20, 48);
        int x0 = Math.Max(0, a.X - m), y0 = Math.Max(0, a.Y - m);
        int x1 = Math.Min(width, a.X + a.W + m), y1 = Math.Min(height, a.Y + a.H + m);
        int rw = x1 - x0, rh = y1 - y0;
        if (rw < 16 || rh < 16) return null;
        // the window cut by the screen's edge (MyWhoosh's back button is a big circle around the top left corner)
        bool clipL = a.X - m < 0, clipT = a.Y - m < 0, clipR = a.X + a.W + m > width, clipB = a.Y + a.H + m > height;

        // edges: where the colour steps across two pixels (an antialiased edge spreads over two)
        var edge = new bool[rw * rh];
        int Px(int x, int y, int c) => px[(y0 + y) * stride + (x0 + x) * 4 + c];
        int Step(int xa, int ya, int xb, int yb) =>
            Math.Max(Math.Abs(Px(xa, ya, 0) - Px(xb, yb, 0)), Math.Max(Math.Abs(Px(xa, ya, 1) - Px(xb, yb, 1)), Math.Abs(Px(xa, ya, 2) - Px(xb, yb, 2))));
        for (int y = 0; y < rh; y++)
            for (int x = 0; x < rw; x++)
            {
                int s = 0;
                if (x > 0 && x < rw - 1) s = Step(x - 1, y, x + 1, y);
                if (y > 0 && y < rh - 1) s = Math.Max(s, Step(x, y - 1, x, y + 1));
                edge[y * rw + x] = s > Edge;
            }

        // the background: flooded from the window's border, never across an edge
        var outside = new bool[rw * rh];
        var queue = new Queue<int>();
        void Seed(int x, int y) { int i = y * rw + x; if (!edge[i] && !outside[i]) { outside[i] = true; queue.Enqueue(i); } }
        // (not from the screen's edge: a button may run into it)
        for (int x = 0; x < rw; x++) { if (!clipT) Seed(x, 0); if (!clipB) Seed(x, rh - 1); }
        for (int y = 0; y < rh; y++) { if (!clipL) Seed(0, y); if (!clipR) Seed(rw - 1, y); }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % rw, y = i / rw;
            if (x > 0) Seed(x - 1, y);
            if (x < rw - 1) Seed(x + 1, y);
            if (y > 0) Seed(x, y - 1);
            if (y < rh - 1) Seed(x, y + 1);
        }

        // the edge is two pixels wide and the flood stops right before it: grown by two more pixels it also swallows
        // thin lines that touch the button (a white container's faint top edge running away from a dark tab in it)
        for (int pass = 0; pass < 2; pass++)
        {
            var grown = (bool[])outside.Clone();
            for (int y = 0; y < rh; y++)
                for (int x = 0; x < rw; x++)
                {
                    int i = y * rw + x;
                    if (outside[i]) continue;
                    if ((x > 0 && outside[i - 1]) || (x < rw - 1 && outside[i + 1]) || (y > 0 && outside[i - rw]) || (y < rh - 1 && outside[i + rw]))
                        grown[i] = true;
                }
            outside = grown;
        }

        // the button: what the flood did not reach, connected to the target's middle
        int cx = a.X - x0 + a.W / 2, cy = a.Y - y0 + a.H / 2;
        int seed = -1;
        for (int ring = 0; ring <= Math.Min(a.W, a.H) / 4 && seed < 0; ring++)
            for (int dy = -ring; dy <= ring && seed < 0; dy++)
                for (int dx = -ring; dx <= ring && seed < 0; dx++)
                    if (!outside[(cy + dy) * rw + cx + dx]) seed = (cy + dy) * rw + cx + dx;
        if (seed < 0) return null;
        var member = new bool[rw * rh];
        member[seed] = true;
        queue.Enqueue(seed);
        int minX = rw, minY = rh, maxX = -1, maxY = -1;
        bool touchesEdge = false;
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % rw, y = i / rw;
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            if ((x == 0 && !clipL) || (y == 0 && !clipT) || (x == rw - 1 && !clipR) || (y == rh - 1 && !clipB)) touchesEdge = true;
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }
        void Visit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= rw || y >= rh) return;
            int j = y * rw + x;
            if (member[j] || outside[j]) return;
            member[j] = true;
            queue.Enqueue(j);
        }
        if (touchesEdge) return null;

        // each row's and column's first and last button pixel
        int h = maxY - minY + 1, w = maxX - minX + 1;
        var left = new int[h]; var right = new int[h]; var top = new int[w]; var bottom = new int[w];
        Array.Fill(left, -1); Array.Fill(top, -1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!member[(minY + y) * rw + minX + x]) continue;
                if (left[y] < 0) left[y] = x;
                right[y] = x;
                if (top[x] < 0) top[x] = y;
                bottom[x] = y;
            }
        // the sides where the middle rows (columns) end: a stray pixel or two sticking out of an edge does not move
        // them (a pill or a circle reaches its side only around its middle: the 10th percentile still does)
        // (cut by the screen's edge, the button may reach its sides anywhere: the back button's quarter circle reaches
        // its right side in its top row; then all rows count, and only the outermost 2 % are left out)
        bool atEdge = (clipL && minX == 0) || (clipT && minY == 0) || (clipR && maxX == rw - 1) || (clipB && maxY == rh - 1);
        int rowFrom = atEdge ? 0 : h / 4, rowTo = atEdge ? h : h - h / 4, colFrom = atEdge ? 0 : w / 4, colTo = atEdge ? w : w - w / 4;
        double lo = atEdge ? 0.02 : 0.1, hi = 1 - lo;
        int l = Percentile(left, rowFrom, rowTo, lo), r = Percentile(right, rowFrom, rowTo, hi);
        int t = Percentile(top, colFrom, colTo, lo), b = Percentile(bottom, colFrom, colTo, hi);
        int bw = r - l + 1, bh = b - t + 1;
        if (bw < 4 || bh < 4) return null;

        // a plausible button for this target: around its middle and of a similar size
        int ccx = cx - minX, ccy = cy - minY;
        if (ccx < l || ccx > r || ccy < t || ccy > b) return null;
        if (bw < a.W * 0.5 || bw > a.W * 2.2 || bh < a.H * 0.5 || bh > a.H * 2.2) return null;
        // ...covering most of the target (not a picture inside a card the eye tells from the page and the edges do not)
        int ix = Math.Max(x0 + minX + l, a.X), iy = Math.Max(y0 + minY + t, a.Y);
        int iw = Math.Min(x0 + minX + l + bw, a.X + a.W) - ix, ih = Math.Min(y0 + minY + t + bh, a.Y + a.H) - iy;
        if (iw <= 0 || ih <= 0 || iw * (double)ih < 0.6 * a.W * a.H) return null;

        // the sides cut off by the screen's edge: their corners are not seen, and the button goes on beyond them
        bool cutL = clipL && minX + l <= 0, cutT = clipT && minY + t <= 0, cutR = clipR && minX + r >= rw - 1, cutB = clipB && minY + b >= rh - 1;
        bool cut = cutL || cutT || cutR || cutB;

        // each corner's radius: a quarter circle fitted to how far its rows and columns start in
        int n = cut ? Math.Min(bw, bh) : Math.Min(bw, bh) / 2;
        var radii = new double[4];       // top left, top right, bottom right, bottom left
        int corner = -1;
        foreach (var (sx, sy) in new[] { (1, 1), (-1, 1), (-1, -1), (1, -1) })
        {
            corner++;
            radii[corner] = double.NaN;
            if ((sx > 0 ? cutL : cutR) || (sy > 0 ? cutT : cutB)) continue;
            var rows = new List<double>();
            var cols = new List<double>();
            for (int v = 0; v < n; v++)
            {
                int y = sy > 0 ? t + v : b - v, x = sx > 0 ? l + v : r - v;
                rows.Add(y >= 0 && y < h && left[y] >= 0 ? Math.Max(0, sx > 0 ? left[y] - l : r - right[y]) : double.NaN);
                cols.Add(x >= 0 && x < w && top[x] >= 0 ? Math.Max(0, sy > 0 ? top[x] - t : b - bottom[x]) : double.NaN);
            }
            radii[corner] = FitRadius(rows, cols, n);
        }
        // the grown flood took one pixel of the button itself: given back
        bw += 2; bh += 2; l--; t--;
        double limit = cut ? Math.Min(bw, bh) : Math.Min(bw, bh) / 2.0;
        // corners beyond the screen's edge: as round as the biggest one seen
        double seen = radii.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max();
        int R(int i) { double v = double.IsNaN(radii[i]) ? seen : radii[i]; return (int)Math.Round(Math.Min(v + (v > 0 ? 1 : 0), limit)); }
        int rr = R(0) is var r0 && cut ? (int)Math.Round(Math.Min(seen + 1, limit)) : r0;
        // a cut side: the rounding seen on the other side goes on beyond the screen's edge
        int ex = x0 + minX + l - (cutL ? rr : 0), ey = y0 + minY + t - (cutT ? rr : 0);
        return new Shape(ex, ey, bw + (cutL ? rr : 0) + (cutR ? rr : 0), bh + (cutT ? rr : 0) + (cutB ? rr : 0), R(0), R(1), R(2), R(3));
    }

    /// <summary>The radius whose quarter circle best matches the insets of a corner's rows and columns.</summary>
    static double FitRadius(List<double> rows, List<double> cols, int n)
    {
        double best = 0, bestErr = double.MaxValue;
        for (double rad = 0; rad <= n; rad += 0.5)
        {
            double err = 0;
            for (int v = 1; v < n; v++)
            {
                double d = rad - v - 0.5;
                double model = v + 0.5 < rad ? rad - Math.Sqrt(rad * rad - d * d) : 0;
                if (!double.IsNaN(rows[v])) err += Math.Min(25, (rows[v] - model) * (rows[v] - model));
                if (!double.IsNaN(cols[v])) err += Math.Min(25, (cols[v] - model) * (cols[v] - model));
            }
            if (err < bestErr) (best, bestErr) = (rad, err);
        }
        return best;
    }

    static int Percentile(int[] values, int from, int to, double p)
    {
        var list = new List<int>();
        for (int i = from; i < to; i++) if (values[i] >= 0) list.Add(values[i]);
        if (list.Count == 0) return p < 0.5 ? 0 : values.Length - 1;
        list.Sort();
        return list[(int)Math.Round(p * (list.Count - 1))];
    }
}
