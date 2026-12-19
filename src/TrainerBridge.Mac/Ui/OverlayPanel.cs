using AppKit;
using CoreGraphics;
using Foundation;
using TrainerBridge.Core;

namespace TrainerBridge.Mac.Ui;

/// <summary>
/// Always-on-top, non-activating, click-through HUD panel. Custom dragged position is stored in
/// <see cref="NSUserDefaults"/> so it never races with <c>config.json</c>.
/// </summary>
sealed class OverlayPanel : NSPanel
{
    const string PrefHasPos = "OverlayHasCustomOrigin";
    const string PrefX = "OverlayOriginX";
    const string PrefY = "OverlayOriginY";

    static readonly CGSize PanelSize = new(260, 108);

    readonly OverlayView _view;
    bool _locked = true;

    public OverlayPanel(string corner)
        : base(ComputeFrame(corner), NSWindowStyle.Borderless | NSWindowStyle.NonactivatingPanel, NSBackingStore.Buffered, false)
    {
        IsOpaque = false;
        BackgroundColor = NSColor.Clear;
        HasShadow = true;
        Level = NSWindowLevel.Status;
        CollectionBehavior = NSWindowCollectionBehavior.CanJoinAllSpaces
            | NSWindowCollectionBehavior.FullScreenAuxiliary
            | NSWindowCollectionBehavior.Stationary;
        IgnoresMouseEvents = true;
        MovableByWindowBackground = false;
        HidesOnDeactivate = false;

        _view = new OverlayView(new CGRect(CGPoint.Empty, PanelSize))
        {
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        ContentView = _view;
    }

    public bool IsLocked
    {
        get => _locked;
        set
        {
            _locked = value;
            IgnoresMouseEvents = value;
            MovableByWindowBackground = !value;
            if (value) SavePosition();
        }
    }

    public bool IsAnimatingHold => _view.IsAnimatingHold;

    public void Update(OverlayState state) => _view.Update(state);

    public void ShowHold(HoldProgress hold) => _view.ShowHold(hold);

    public void ResetPosition(string corner)
    {
        var defaults = NSUserDefaults.StandardUserDefaults;
        defaults.RemoveObject(PrefHasPos);
        defaults.RemoveObject(PrefX);
        defaults.RemoveObject(PrefY);
        SetFrame(ComputeFrame(corner), display: true);
    }

    void SavePosition()
    {
        var defaults = NSUserDefaults.StandardUserDefaults;
        defaults.SetBool(true, PrefHasPos);
        defaults.SetDouble(Frame.X, PrefX);
        defaults.SetDouble(Frame.Y, PrefY);
    }

    static CGRect ComputeFrame(string corner)
    {
        var defaults = NSUserDefaults.StandardUserDefaults;
        if (defaults.BoolForKey(PrefHasPos))
            return new CGRect(defaults.DoubleForKey(PrefX), defaults.DoubleForKey(PrefY), PanelSize.Width, PanelSize.Height);

        var vf = NSScreen.MainScreen?.VisibleFrame ?? new CGRect(0, 0, 1440, 900);
        const double margin = 24;
        double x = corner.EndsWith("Left", StringComparison.OrdinalIgnoreCase)
            ? vf.Left + margin
            : vf.Right - PanelSize.Width - margin;
        // AppKit origin is bottom-left.
        double y = corner.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase)
            ? vf.Top + margin
            : vf.Bottom - PanelSize.Height - margin;
        return new CGRect(x, y, PanelSize.Width, PanelSize.Height);
    }
}
