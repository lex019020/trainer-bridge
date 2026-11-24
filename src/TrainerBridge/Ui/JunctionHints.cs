using System.Drawing.Drawing2D;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>A button badge over a junction tile, in screen pixels, in the colour of the Click button.</summary>
readonly record struct HintBadge(int X, int Y, int Diameter, string Letter, Color Color, bool Selected);

/// <summary>
/// While MyWhoosh shows junction tiles, puts a small round badge with the Click letter (Z, Y, A) on each tile's top edge.
/// Looks for tiles about three times a second, only while MyWhoosh is in front.
/// </summary>
sealed class JunctionHints : IDisposable
{
    readonly Dictionary<TurnDirection, (string Letter, Color Color)> _letters = [];
    readonly JunctionChooser _junctions;
    readonly SynchronizationContext _ui;
    readonly JunctionHintForm _form = new();
    readonly CancellationTokenSource _cts = new();

    public JunctionHints(BridgeConfig cfg, JunctionChooser junctions, SynchronizationContext ui)
    {
        _junctions = junctions;
        _ui = ui;
        var colors = new Dictionary<string, string>(cfg.ClickButtonColors, StringComparer.OrdinalIgnoreCase);
        foreach (var (letter, dirText) in cfg.ClickJunction)
            if (Enum.TryParse<TurnDirection>(dirText, ignoreCase: true, out var d))
                _letters.TryAdd(d, (letter.ToUpperInvariant(), ParseColor(colors.GetValueOrDefault(letter))));
        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    static Color ParseColor(string? text)
    {
        try { if (!string.IsNullOrWhiteSpace(text)) return ColorTranslator.FromHtml(text); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { Log.Warn($"junction hints: bad colour '{text}'"); }
        return Color.FromArgb(60, 60, 70);
    }

    async Task LoopAsync(CancellationToken ct)
    {
        int misses = 0;
        bool shown = false, failed = false;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(300, ct); } catch (OperationCanceledException) { return; }
            try
            {
                var tiles = _junctions.MyWhooshInFront ? _junctions.Find() : [];
                // tiles are in primary-screen pixels; the window wants desktop coordinates
                var origin = Screen.PrimaryScreen!.Bounds.Location;
                if (origin != Point.Empty) tiles = tiles.Select(t => t with { X = t.X + origin.X, Y = t.Y + origin.Y }).ToList();
                if (tiles.Count == 0)
                {
                    // a rider passing in front of the tiles must not make the badges blink
                    if (!shown || ++misses < 3) continue;
                    shown = false;
                    _ui.Post(_ => _form.SetBadges([]), null);
                    continue;
                }
                misses = 0;
                var badges = tiles.Where(t => _letters.ContainsKey(t.Direction))
                    .Select(t => new HintBadge(t.Badge.X, t.Badge.Y, t.Badge.Diameter, _letters[t.Direction].Letter, _letters[t.Direction].Color, t.Selected)).ToList();
                if (!shown) Log.Info($"junction hints: {string.Join(" ", badges.Select(b => b.Selected ? $"[{b.Letter}]" : b.Letter))}");
                shown = true;
                _ui.Post(_ => _form.SetBadges(badges), null);
                failed = false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!failed) Log.Warn($"junction hints: {ex.Message}");
                failed = true;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _form.Dispose();
    }
}

/// <summary>Borderless, click-through, never-focused window shaped as the badges.</summary>
sealed class JunctionHintForm : Form
{
    IReadOnlyList<HintBadge> _badges = [];

    public JunctionHintForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(22, 22, 28);
        Opacity = 0.92; // also makes the layered window visible
        DoubleBuffered = true;
        Text = "Trainer Bridge junction hints";
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    public void SetBadges(IReadOnlyList<HintBadge> badges)
    {
        if (badges.SequenceEqual(_badges)) return;
        _badges = badges;
        if (badges.Count == 0) { Hide(); return; }
        int left = badges.Min(b => b.X - b.Diameter / 2), top = badges.Min(b => b.Y - b.Diameter / 2);
        int right = badges.Max(b => b.X + b.Diameter / 2 + 1), bottom = badges.Max(b => b.Y + b.Diameter / 2 + 1);
        Bounds = new Rectangle(left, top, right - left, bottom - top);
        using var path = new GraphicsPath();
        foreach (var b in badges) path.AddEllipse(b.X - b.Diameter / 2 - left, b.Y - b.Diameter / 2 - top, b.Diameter, b.Diameter);
        Region = new Region(path);
        Invalidate();
        if (!Visible) Show();
        TopMost = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var b in _badges)
        {
            var r = new RectangleF(b.X - b.Diameter / 2 - Left, b.Y - b.Diameter / 2 - Top, b.Diameter, b.Diameter);
            // the button colour; the already chosen tile's badge is dimmed
            var fill = b.Selected ? Blend(b.Color, BackColor, 0.55) : b.Color;
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using var ring = new Pen(b.Selected ? Color.FromArgb(110, 110, 120) : Color.White, Math.Max(1.5f, b.Diameter / 16f));
            float inset = ring.Width / 2 + 0.5f;
            g.DrawEllipse(ring, r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset);
            using var font = new Font("Segoe UI Semibold", b.Diameter * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            bool light = (0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B) / 255 > 0.62;
            using var text = new SolidBrush(light ? Color.FromArgb(25, 25, 30) : b.Selected ? Color.FromArgb(185, 185, 195) : Color.White);
            g.DrawString(b.Letter, font, text, new RectangleF(r.X, r.Y + b.Diameter * 0.03f, r.Width, r.Height), fmt);
        }

        static Color Blend(Color a, Color b, double t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }
}
