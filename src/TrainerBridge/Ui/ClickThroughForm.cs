using System.Runtime.InteropServices;

namespace TrainerBridge.Ui;

/// <summary>
/// A window over the game (the gear window, the hints, the menu frame): borderless, not in the taskbar or alt-tab, never
/// takes the focus, top-most, layered (an opacity or per-pixel alpha) and transparent to the mouse, so that clicks reach
/// the game; optionally left out of screen captures (the bridge reads the screen to recognise MyWhoosh).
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
