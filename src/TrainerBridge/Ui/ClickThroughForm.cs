using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TrainerBridge.Ui;

/// <summary>
/// A window over the game (the gear window, the hints, the menu frame): borderless, not in the taskbar or alt-tab, never
/// takes the focus, top-most, layered (an opacity or per-pixel alpha) and transparent to the mouse, so that clicks reach
/// the game; optionally left out of screen captures (the bridge reads the screen to recognise MyWhoosh). Placed again
/// when the displays change (a TV attached or made the main screen after the bridge started at sign-in) or its dpi does.
/// </summary>
abstract class ClickThroughForm : Form
{
    readonly bool _excludeFromCapture;

    protected ClickThroughForm(bool excludeFromCapture)
    {
        _excludeFromCapture = excludeFromCapture;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // (a static event: unsubscribed in Dispose, or it would keep the window alive)
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
    }

    /// <summary>The displays or this window's dpi changed (on the UI thread): place the window again.</summary>
    protected virtual void OnDisplayChanged() { }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);   // (moves and scales the window as Windows suggests: placed again after it)
        OnDisplayChanged();
    }

    void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        // raised on the system events' thread or through the context that subscribed: on the UI thread, once it settled
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) OnDisplayChanged(); }); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }   // the window went meanwhile
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
        base.Dispose(disposing);
    }

    protected override bool ShowWithoutActivation => true;

    /// <summary>
    /// The window's paint through a scale, for pictures bigger than the screen gives (the previews): on a bitmap at its
    /// dpi, since its fonts are in points, in its rounded shape.
    /// </summary>
    internal Bitmap PaintZoomed(float zoom, float radius)
    {
        var bmp = new Bitmap((int)Math.Ceiling(Width * zoom), (int)Math.Ceiling(Height * zoom));
        bmp.SetResolution(DeviceDpi, DeviceDpi);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.ScaleTransform(zoom, zoom);
        using (var path = Draw.Rounded(new RectangleF(0, 0, Width, Height), radius))
        using (var back = new SolidBrush(BackColor))
        {
            g.FillPath(back, path);
            g.SetClip(path);
        }
        OnPaint(new PaintEventArgs(g, new Rectangle(0, 0, Width, Height)));
        return bmp;
    }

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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_excludeFromCapture) SetWindowDisplayAffinity(Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
    }

    /// <summary>
    /// Above the other top-most windows again (a full-screen game can push it down, the hints go over the frame), without
    /// taking the focus; no SWP_SHOWWINDOW: a hidden window stays hidden.
    /// </summary>
    protected void ReassertTopMost() =>
        SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_TOPMOST, NOSIZE | NOMOVE | NOACTIVATE

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}
