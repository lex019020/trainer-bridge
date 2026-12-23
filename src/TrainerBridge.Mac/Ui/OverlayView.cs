using AppKit;
using CoreGraphics;
using Foundation;
using TrainerBridge.Core;

namespace TrainerBridge.Mac.Ui;

/// <summary>
/// Draws <see cref="OverlayState"/> from <c>BridgeEngine.Overlay()</c> and <see cref="HoldProgress"/> inside the
/// click-through macOS HUD panel.
/// </summary>
sealed class OverlayView : NSView
{
    OverlayState? _state;
    HoldProgress? _hold;
    DateTime _holdEndUtc;

    const int QuietMs = 400;
    const int FlashMs = 500;
    const int FadeMs = 220;

    public OverlayView(CGRect frame) : base(frame) { }

    public override bool IsFlipped => true;

    public bool IsAnimatingHold
    {
        get
        {
            if (_hold is not { } h) return false;
            if (h.Stage == HoldStage.Started) return true;
            var elapsed = (DateTime.UtcNow - _holdEndUtc).TotalMilliseconds;
            return elapsed < (h.Stage == HoldStage.Fired ? FlashMs : FadeMs);
        }
    }

    public void Update(OverlayState state)
    {
        if (state == _state && !IsAnimatingHold) return;
        _state = state;
        NeedsDisplay = true;
    }

    public void ShowHold(HoldProgress hold)
    {
        if (hold.Stage != HoldStage.Started && _hold is { } prev && prev.StartUtc != hold.StartUtc) return;
        _hold = hold;
        _holdEndUtc = DateTime.UtcNow;
        NeedsDisplay = true;
    }

    public override void DrawRect(CGRect dirtyRect)
    {
        var bounds = Bounds;
        NSColor.Clear.Set();
        NSGraphics.RectFill(bounds);

        // Rounded translucent dark card
        var cardRect = bounds.Inset(1, 1);
        var card = NSBezierPath.FromRoundedRect(cardRect, 12, 12);
        NSColor.FromRgba(0.08f, 0.09f, 0.11f, 0.84f).SetFill();
        card.Fill();
        NSColor.FromRgba(1f, 1f, 1f, 0.18f).SetStroke();
        card.LineWidth = 1f;
        card.Stroke();

        if (_state is not { } s) return;

        // 1. Top-left: Big value (gear / ERG target / intensity) + unit
        var bigFont = NSFont.SystemFontOfSize(34, NSFontWeight.Heavy);
        var unitFont = NSFont.SystemFontOfSize(12, NSFontWeight.Semibold);
        var bigAttrs = TextAttrs(bigFont, NSColor.White);
        var unitAttrs = TextAttrs(unitFont, NSColor.FromRgba(1f, 1f, 1f, 0.6f));

        var bigNs = new NSString(s.BigText);
        var bigSize = bigNs.StringSize(bigAttrs);
        bigNs.DrawAtPoint(new CGPoint(12, 8), bigAttrs);

        var unitNs = new NSString(s.UnitText);
        unitNs.DrawAtPoint(new CGPoint(12 + bigSize.Width + 4, 28), unitAttrs);

        // 2. Top-right: Mode pill
        var modeText = string.IsNullOrWhiteSpace(s.Mode) ? "IDLE" : s.Mode.ToUpperInvariant();
        var modeFont = NSFont.SystemFontOfSize(11, NSFontWeight.Bold);
        var modeAttrs = TextAttrs(modeFont, NSColor.White);
        var modeNs = new NSString(modeText);
        var modeSize = modeNs.StringSize(modeAttrs);
        nfloat pillW = modeSize.Width + 14;
        nfloat pillH = modeSize.Height + 4;
        var pillRect = new CGRect(bounds.Width - pillW - 12, 10, pillW, pillH);
        var pill = NSBezierPath.FromRoundedRect(pillRect, 5, 5);
        ModeColor(modeText).SetFill();
        pill.Fill();
        modeNs.DrawAtPoint(new CGPoint(pillRect.X + 7, pillRect.Y + 2), modeAttrs);

        // 3. Right detail line + optional ride clock
        var detailFont = NSFont.MonospacedDigitSystemFontOfSize(11, NSFontWeight.Medium);
        var detailAttrs = TextAttrs(detailFont, NSColor.FromRgba(1f, 1f, 1f, 0.85f));
        var detailText = string.IsNullOrEmpty(s.RideTime) ? s.Detail : $"{s.Detail} · {s.RideTime}";
        if (!string.IsNullOrWhiteSpace(detailText))
        {
            var detailNs = new NSString(detailText);
            var detailSize = detailNs.StringSize(detailAttrs);
            nfloat maxDetailW = bounds.Width - 24;
            nfloat drawW = (nfloat)Math.Min((double)detailSize.Width, (double)maxDetailW);
            nfloat x = (nfloat)Math.Max(12.0, (double)(bounds.Width - drawW - 12));
            detailNs.DrawString(new CGRect(x, 32, drawW + 2, 16), detailAttrs);
        }

        // 4. Middle status line: Hold progress bar OR warning OR switch hint
        nfloat midY = 56;
        if (TryGetHoldFraction(out double frac, out string holdLabel, out bool fired))
        {
            var trackRect = new CGRect(12, midY + 2, bounds.Width - 24, 5);
            NSColor.FromRgba(1f, 1f, 1f, 0.16f).SetFill();
            NSBezierPath.FromRoundedRect(trackRect, 2.5f, 2.5f).Fill();

            var fillW = Math.Max(4, trackRect.Width * (nfloat)Math.Clamp(frac, 0, 1));
            var fillRect = new CGRect(trackRect.X, trackRect.Y, fillW, trackRect.Height);
            (fired ? NSColor.SystemGreen : NSColor.FromRgba(0.85f, 0.28f, 0.56f, 1f)).SetFill();
            NSBezierPath.FromRoundedRect(fillRect, 2.5f, 2.5f).Fill();

            var holdAttrs = TextAttrs(NSFont.SystemFontOfSize(10, NSFontWeight.Semibold),
                fired ? NSColor.SystemGreen : NSColor.FromRgba(0.95f, 0.55f, 0.75f, 1f));
            new NSString(holdLabel).DrawString(new CGRect(12, midY + 9, bounds.Width - 24, 14), holdAttrs);
        }
        else if (!string.IsNullOrWhiteSpace(s.Warning))
        {
            var warnAttrs = TextAttrs(NSFont.SystemFontOfSize(11, NSFontWeight.Medium), NSColor.SystemOrange);
            new NSString(s.Warning).DrawString(new CGRect(12, midY + 4, bounds.Width - 24, 16), warnAttrs);
        }
        else if (s.CanSwitch && !string.IsNullOrWhiteSpace(s.NextMode))
        {
            var hintAttrs = TextAttrs(NSFont.SystemFontOfSize(10, NSFontWeight.Regular), NSColor.FromRgba(1f, 1f, 1f, 0.58f));
            var hint = $"+ / {s.DownLetter} shift  ·  hold B → {s.NextMode}";
            new NSString(hint).DrawString(new CGRect(12, midY + 4, bounds.Width - 24, 16), hintAttrs);
        }

        // 5. Bottom link dots row
        nfloat dotY = bounds.Height - 20;
        nfloat cursorX = 12;
        cursorX = DrawDot(cursorX, dotY, "Trainer", s.Trainer);
        cursorX = DrawDot(cursorX, dotY, s.LeftClick is not null ? "R" : "Click", s.Click);
        if (s.LeftClick is { } leftDot)
            cursorX = DrawDot(cursorX, dotY, "L", leftDot);
        DrawDot(cursorX, dotY, "App", s.App);
    }

    nfloat DrawDot(nfloat x, nfloat y, string label, LinkDot dot)
    {
        var circle = NSBezierPath.FromOvalInRect(new CGRect(x, y + 3, 7, 7));
        DotColor(dot).SetFill();
        circle.Fill();

        var attrs = TextAttrs(NSFont.MonospacedDigitSystemFontOfSize(10, NSFontWeight.Semibold), NSColor.FromRgba(1f, 1f, 1f, 0.85f));
        var ns = new NSString(label);
        var sz = ns.StringSize(attrs);
        ns.DrawAtPoint(new CGPoint(x + 10, y), attrs);
        return x + 10 + sz.Width + 10;
    }

    bool TryGetHoldFraction(out double fraction, out string label, out bool fired)
    {
        fraction = 0;
        label = "";
        fired = false;
        if (_hold is not { } h) return false;

        var now = DateTime.UtcNow;
        var heldMs = (now - h.StartUtc).TotalMilliseconds;
        if (h.Stage == HoldStage.Started)
        {
            if (heldMs < QuietMs) return false;
            fraction = Math.Clamp((heldMs - QuietMs) / Math.Max(1, h.DurationMs - QuietMs), 0, 1);
            label = $"Hold {h.Letter}: {h.What}";
            return true;
        }
        var sinceEnd = (now - _holdEndUtc).TotalMilliseconds;
        if (h.Stage == HoldStage.Fired && sinceEnd < FlashMs)
        {
            fraction = 1;
            fired = true;
            label = h.What;
            return true;
        }
        if (h.Stage == HoldStage.Released && sinceEnd < FadeMs && (_holdEndUtc - h.StartUtc).TotalMilliseconds >= QuietMs)
        {
            var peak = Math.Clamp(((_holdEndUtc - h.StartUtc).TotalMilliseconds - QuietMs) / Math.Max(1, h.DurationMs - QuietMs), 0, 1);
            fraction = peak * (1 - sinceEnd / FadeMs);
            label = $"Hold {h.Letter}: {h.What}";
            return true;
        }
        _hold = null;
        return false;
    }

    static NSDictionary TextAttrs(NSFont? font, NSColor color) =>
        font is not null
            ? new NSDictionary(NSStringAttributeKey.Font, font, NSStringAttributeKey.ForegroundColor, color)
            : new NSDictionary(NSStringAttributeKey.ForegroundColor, color);

    static NSColor DotColor(LinkDot dot) => dot switch
    {
        LinkDot.On => NSColor.SystemGreen,
        LinkDot.Reconnecting => NSColor.SystemYellow,
        _ => NSColor.SystemRed,
    };

    static NSColor ModeColor(string mode) => mode switch
    {
        "SIM" => NSColor.SystemBlue,
        "FLAT" => NSColor.SystemTeal,
        "ERG" => NSColor.SystemOrange,
        "SPRINT" => NSColor.SystemRed,
        _ => NSColor.DarkGray,
    };
}
