using System.Drawing.Drawing2D;
using TrainerBridge.Core;

namespace TrainerBridge.Ui;

/// <summary>A button badge over a junction tile, in screen pixels.</summary>
readonly record struct HintBadge(int X, int Y, int Diameter, string Letter, bool Selected);

/// <summary>
/// While MyWhoosh shows junction tiles, puts a small round badge with the Click letter (Z, Y, A) on each tile's top edge.
/// Looks for tiles about three times a second, only while MyWhoosh is in front.
/// </summary>
sealed class JunctionHints : IDisposable
{
    readonly Dictionary<TurnDirection, string> _letters = [];
    readonly SynchronizationContext _ui;
    readonly JunctionHintForm _form = new();
    readonly CancellationTokenSource _cts = new();

    public JunctionHints(BridgeConfig cfg, SynchronizationContext ui)
    {
        _ui = ui;
        foreach (var (letter, dirText) in cfg.ClickJunction)
            if (Enum.TryParse<TurnDirection>(dirText, ignoreCase: true, out var d)) _letters.TryAdd(d, letter.ToUpperInvariant());
        _ = Task.Run(() => LoopAsync(_cts.Token));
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
                var tiles = JunctionClicker.MyWhooshInFront() ? JunctionClicker.Find() : [];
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
                    .Select(t => new HintBadge(t.Badge.X, t.Badge.Y, t.Badge.Diameter, _letters[t.Direction], t.Selected)).ToList();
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
            using var ring = new Pen(b.Selected ? Color.FromArgb(120, 120, 130) : Color.White, Math.Max(1.5f, b.Diameter / 14f));
            float inset = ring.Width / 2 + 0.5f;
            g.DrawEllipse(ring, r.X + inset, r.Y + inset, r.Width - 2 * inset, r.Height - 2 * inset);
            using var font = new Font("Segoe UI Semibold", b.Diameter * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(b.Selected ? Color.FromArgb(150, 150, 160) : Color.White);
            g.DrawString(b.Letter, font, brush, new RectangleF(r.X, r.Y + b.Diameter * 0.03f, r.Width, r.Height), fmt);
        }
    }
}
