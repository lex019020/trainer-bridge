using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TrainerBridge.Ui;

/// <summary>
/// The look of Windows 11 (Fluent) for the setup and settings windows, drawn by hand in WinForms: the colours, the type
/// and small helpers. Light theme; sizes in 96-dpi pixels, scaled with <see cref="Fluent.Px"/>.
/// </summary>
static class Fluent
{
    public static readonly Color Window = Color.FromArgb(243, 243, 243);     // behind everything (Mica-like grey)
    public static readonly Color Layer = Color.FromArgb(251, 251, 251);      // the content area
    public static readonly Color Card = Color.White;
    public static readonly Color Stroke = Color.FromArgb(229, 229, 229);
    public static readonly Color StrokeStrong = Color.FromArgb(206, 206, 206);
    public static readonly Color Divider = Color.FromArgb(238, 238, 238);
    public static readonly Color Text = Color.FromArgb(27, 27, 27);
    public static readonly Color TextSecondary = Color.FromArgb(92, 92, 92);
    public static readonly Color TextTertiary = Color.FromArgb(128, 128, 128);
    public static readonly Color Subtle = Color.FromArgb(234, 234, 234);     // a selected item in the side menu
    public static readonly Color SubtleHover = Color.FromArgb(238, 238, 238);
    public static readonly Color Accent = Color.FromArgb(0, 95, 184);
    public static readonly Color AccentHover = Color.FromArgb(26, 111, 194);
    public static readonly Color AccentPressed = Color.FromArgb(0, 74, 152);
    public static readonly Color Success = Color.FromArgb(15, 123, 15);
    public static readonly Color Caution = Color.FromArgb(157, 93, 0);
    public static readonly Color Critical = Color.FromArgb(196, 43, 28);
    public static readonly Color Orange = Color.FromArgb(202, 80, 16);

    static readonly string Family = Installed("Segoe UI Variable Text") ?? "Segoe UI";
    static readonly string FamilyStrong = Installed("Segoe UI Semibold") ?? "Segoe UI";

    // shared: never dispose them
    public static readonly Font Body = new(Family, 10.5f);
    public static readonly Font BodyStrong = new(FamilyStrong, 10.5f);
    public static readonly Font Caption = new(Family, 9f);
    public static readonly Font Subtitle = new(FamilyStrong, 14f);
    public static readonly Font Title = new(FamilyStrong, 20f);

    /// <summary>The colour behind a control: its first ancestor with a solid background (a card's white, the window's grey).</summary>
    public static Color Behind(Control c)
    {
        for (var p = c.Parent; p is not null; p = p.Parent)
            if (p.BackColor.A == 255) return p.BackColor;
        return Layer;
    }

    static string? Installed(string name)
    {
        using var all = new System.Drawing.Text.InstalledFontCollection();
        return all.Families.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? name : null;
    }

    /// <summary>96-dpi pixels in this control's DPI.</summary>
    public static int Px(this Control c, int px) => (int)Math.Round(px * c.DeviceDpi / 96.0);
    public static float PxF(this Control c, float px) => px * c.DeviceDpi / 96f;

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>A rounded rectangle filled and outlined, 0.5 px in so the 1 px line is crisp.</summary>
    public static void FillRounded(Graphics g, RectangleF r, float radius, Color fill, Color? border = null, float width = 1)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var inner = RectangleF.Inflate(r, -width / 2, -width / 2);
        using var path = Round(inner, radius);
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        if (border is { } c) using (var pen = new Pen(c, width)) g.DrawPath(pen, path);
    }

    /// <summary>The title bar in the window's grey (Windows 11; ignored elsewhere).</summary>
    public static void BlendTitleBar(Form form)
    {
        try
        {
            int color = Window.R | Window.G << 8 | Window.B << 16;
            DwmSetWindowAttribute(form.Handle, 35 /* DWMWA_CAPTION_COLOR */, ref color, sizeof(int));
        }
        catch (Exception) { }
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>A label in the theme: transparent over cards, optionally wrapping (see <see cref="Wraps"/>).</summary>
    public static Label Label(string text, Font? font = null, Color? color = null, Padding? margin = null) => new()
    {
        Text = text, AutoSize = true, BackColor = Color.Transparent, Font = font ?? Body, ForeColor = color ?? Text,
        Margin = margin ?? Padding.Empty, UseMnemonic = false,
    };

    public static LinkLabel Link(string text, Padding? margin = null) => new()
    {
        Text = text, AutoSize = true, BackColor = Color.Transparent, Font = Body, LinkColor = Accent, ActiveLinkColor = AccentPressed,
        VisitedLinkColor = Accent, LinkBehavior = LinkBehavior.HoverUnderline, Margin = margin ?? Padding.Empty,
    };
}

/// <summary>A white card with a rounded border: a one-column table that grows with what is in it.</summary>
class Card : TableLayoutPanel
{
    public Card()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        ColumnCount = 1;
        GrowStyle = TableLayoutPanelGrowStyle.AddRows;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        BackColor = Fluent.Card;
        Padding = new Padding(16, 12, 16, 12);
        Margin = new Padding(0, 0, 0, 4);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Fill { get; set; } = Fluent.Card;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Border { get; set; } = Fluent.Stroke;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float BorderWidth { get; set; } = 1;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 6;

    /// <summary>Adds a control in the next row.</summary>
    public T Add<T>(T c) where T : Control
    {
        RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, RowCount - 1);
        return c;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Fluent.Behind(this));
        Fluent.FillRounded(e.Graphics, new RectangleF(0, 0, Width, Height), this.PxF(Radius), Fill, Border, this.PxF(BorderWidth));
    }
}

/// <summary>
/// A settings card (Fluent's SettingsCard group): rows of an optional icon, a title with a line under it, and a control
/// on the right, divided by thin lines.
/// </summary>
sealed class SettingsGroup : Card
{
    public SettingsGroup() { Padding = new Padding(0); }

    public sealed record Row(TableLayoutPanel Panel, Label Title, Label? Description);

    public Row AddRow(string title, string? description, Control? trailing = null, Control? leading = null)
    {
        if (Controls.Count > 0) Add(new Divider());
        var row = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 3, RowCount = 1,
            BackColor = Color.Transparent, Padding = new Padding(16, 10, 16, 10), Margin = Padding.Empty,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        if (leading is not null)
        {
            leading.Margin = new Padding(0, 2, 14, 0);
            leading.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            row.Controls.Add(leading, 0, 0);
        }
        var text = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill,
            BackColor = Color.Transparent, Margin = Padding.Empty,
        };
        var t = Fluent.Label(title);
        text.Controls.Add(t);
        Label? d = null;
        if (description is not null)
        {
            d = Fluent.Label(description, Fluent.Caption, Fluent.TextSecondary, new Padding(0, 1, 0, 0));
            text.Controls.Add(d);
        }
        row.Controls.Add(text, 1, 0);
        if (trailing is not null)
        {
            trailing.Anchor = AnchorStyles.Right;
            trailing.Margin = new Padding(16, 0, 0, 0);
            row.Controls.Add(trailing, 2, 0);
        }
        Add(row);
        return new Row(row, t, d);
    }
}

/// <summary>A 1 px line across a card.</summary>
sealed class Divider : Control
{
    public Divider() { Height = 1; Dock = DockStyle.Top; Margin = Padding.Empty; BackColor = Fluent.Divider; }
}

/// <summary>Fluent's InfoBar: a tinted card with an icon, an optional title in bold and the text under it.</summary>
sealed class InfoBar : Card
{
    readonly Glyph _glyph = new() { Kind = GlyphKind.Info };
    public Label? Title { get; }
    public Label Message { get; }

    public InfoBar(string text, GlyphKind kind = GlyphKind.Info, string? title = null)
    {
        ColumnCount = 2;
        ColumnStyles.Clear();
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = new Padding(14, 10, 14, 10);
        _glyph.Margin = new Padding(0, 1, 10, 0);
        Message = Fluent.Label(text, Fluent.Body);
        Controls.Add(_glyph, 0, 0);
        if (title is null) Controls.Add(Message, 1, 0);
        else
        {
            RowCount = 2;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Title = Fluent.Label(title, Fluent.BodyStrong, margin: new Padding(0, 0, 0, 2));
            Controls.Add(Title, 1, 0);
            Controls.Add(Message, 1, 1);
        }
        Kind = kind;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public GlyphKind Kind
    {
        get => _glyph.Kind;
        set
        {
            _glyph.Kind = value;
            (Fill, Border) = value switch
            {
                GlyphKind.Success => (Color.FromArgb(223, 246, 221), Color.FromArgb(185, 225, 181)),
                GlyphKind.Warning => (Color.FromArgb(255, 244, 206), Color.FromArgb(240, 214, 140)),
                GlyphKind.Error => (Color.FromArgb(253, 231, 233), Color.FromArgb(240, 190, 194)),
                _ => (Color.FromArgb(244, 249, 255), Color.FromArgb(201, 221, 242)),
            };
            Invalidate();
        }
    }
}

public enum GlyphKind { Info, Success, Warning, Error, Pending, Off, Number }

/// <summary>A round status icon: a tick, "!", "✕", "i", an empty ring, or a number.</summary>
sealed class Glyph : Control
{
    GlyphKind _kind;
    string _number = "";

    public Glyph()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
        Size = new Size(20, 20);
        TabStop = false;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Size = new Size(this.Px(20), this.Px(20)); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public GlyphKind Kind { get => _kind; set { if (_kind != value) { _kind = value; Invalidate(); } } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Number { get => _number; set { _number = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Tint { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = Math.Min(Width, Height) - 1;
        var r = new RectangleF(0.5f, 0.5f, s, s);
        Color c = Tint ?? _kind switch
        {
            GlyphKind.Success => Fluent.Success, GlyphKind.Warning => Fluent.Caution, GlyphKind.Error => Fluent.Critical,
            GlyphKind.Info => Fluent.Accent, _ => Fluent.TextTertiary,
        };
        if (_kind is GlyphKind.Pending or GlyphKind.Off or GlyphKind.Number)
        {
            using var pen = new Pen(c, Math.Max(1.2f, s / 13));
            if (_kind == GlyphKind.Off) pen.DashPattern = [2, 2];
            g.DrawEllipse(pen, RectangleF.Inflate(r, -pen.Width / 2, -pen.Width / 2));
            if (_kind == GlyphKind.Number) Center(g, _number, c, s * 0.55f);
            return;
        }
        using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
        using var w = new Pen(Color.White, Math.Max(1.5f, s / 10)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.X + s / 2, cy = r.Y + s / 2, u = s / 20;
        switch (_kind)
        {
            case GlyphKind.Success:
                g.DrawLines(w, [new PointF(cx - 4.5f * u, cy + 0.2f * u), new PointF(cx - 1.2f * u, cy + 3.4f * u), new PointF(cx + 4.8f * u, cy - 3.6f * u)]);
                break;
            case GlyphKind.Error:
                g.DrawLine(w, cx - 3.5f * u, cy - 3.5f * u, cx + 3.5f * u, cy + 3.5f * u);
                g.DrawLine(w, cx + 3.5f * u, cy - 3.5f * u, cx - 3.5f * u, cy + 3.5f * u);
                break;
            case GlyphKind.Warning:
                g.DrawLine(w, cx, cy - 4.5f * u, cx, cy + 1.2f * u);
                g.DrawLine(w, cx, cy + 4.2f * u, cx, cy + 4.3f * u);
                break;
            default:
                g.DrawLine(w, cx, cy - 0.8f * u, cx, cy + 4.5f * u);
                g.DrawLine(w, cx, cy - 4.3f * u, cx, cy - 4.2f * u);
                break;
        }
    }

    void Center(Graphics g, string text, Color c, float size)
    {
        using var f = new Font(Fluent.Caption.FontFamily, Math.Max(7, size * 72 / DeviceDpi), FontStyle.Regular);
        var sz = g.MeasureString(text, f);
        using var b = new SolidBrush(c);
        g.DrawString(text, f, b, (Width - sz.Width) / 2 + 0.5f, (Height - sz.Height) / 2 + 0.5f);
    }
}

/// <summary>Fluent's ToggleSwitch: "On" / "Off" and a pill with a knob; a check box underneath (keyboard, accessibility).</summary>
sealed class ToggleSwitch : CheckBox
{
    bool _hover;

    public ToggleSwitch(bool on = false)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.SupportsTransparentBackColor, true);
        Checked = on;
        AutoSize = false;
        Size = new Size(84, 24);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = Fluent.Body;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Size = new Size(this.Px(84), this.Px(24)); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Fluent.Behind(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = this.PxF(40), h = this.PxF(20);
        var pill = new RectangleF(Width - w - 1, (Height - h) / 2, w, h);
        string label = Checked ? "On" : "Off";
        using (var tb = new SolidBrush(Enabled ? Fluent.Text : Fluent.TextTertiary))
        {
            var sz = g.MeasureString(label, Font);
            g.DrawString(label, Font, tb, pill.X - this.PxF(10) - sz.Width, (Height - sz.Height) / 2);
        }
        if (Checked)
        {
            Fluent.FillRounded(g, pill, h / 2, !Enabled ? Fluent.StrokeStrong : _hover ? Fluent.AccentHover : Fluent.Accent);
            float k = this.PxF(12);
            using var b = new SolidBrush(Color.White);
            g.FillEllipse(b, pill.Right - this.PxF(4) - k, pill.Y + (h - k) / 2, k, k);
        }
        else
        {
            Fluent.FillRounded(g, pill, h / 2, _hover ? Color.FromArgb(243, 243, 243) : Color.Transparent, Enabled ? Fluent.TextSecondary : Fluent.StrokeStrong);
            float k = this.PxF(10);
            using var b = new SolidBrush(Enabled ? Fluent.TextSecondary : Fluent.StrokeStrong);
            g.FillEllipse(b, pill.X + this.PxF(5), pill.Y + (h - k) / 2, k, k);
        }
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Fluent.Text, 1) { DashStyle = DashStyle.Dot })
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>A Fluent button: the accent one (the step forward, Save) or the standard white one.</summary>
sealed class FluentButton : Button
{
    bool _hover, _down;

    public FluentButton(string text, bool accent = false)
    {
        Text = text;
        Accent = accent;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Font = Fluent.Body;
        AutoSize = false;
        Size = new Size(120, 32);
        Margin = new Padding(8, 0, 0, 0);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Accent { get; set; }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        using var g = CreateGraphics();
        int w = (int)g.MeasureString(Text, Font).Width + this.Px(40);
        Size = new Size(Math.Max(this.Px(Accent ? 120 : 96), w), this.Px(32));
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (IsHandleCreated) OnHandleCreated(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Fluent.Behind(this));
        var r = new RectangleF(0, 0, Width, Height);
        Color fill, text, border;
        if (!Enabled) (fill, text, border) = Accent ? (Fluent.StrokeStrong, Color.White, Fluent.StrokeStrong) : (Color.FromArgb(249, 249, 249), Fluent.TextTertiary, Fluent.Stroke);
        else if (Accent) (fill, text, border) = (_down ? Fluent.AccentPressed : _hover ? Fluent.AccentHover : Fluent.Accent, Color.White, Color.Transparent);
        else (fill, text, border) = (_down ? Color.FromArgb(245, 245, 245) : _hover ? Color.FromArgb(249, 249, 249) : Color.White, Fluent.Text, Fluent.StrokeStrong);
        Fluent.FillRounded(g, r, this.PxF(4), fill, border == Color.Transparent ? null : border);
        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Fluent.Text, 1.5f))
                g.DrawPath(pen, Fluent.Round(RectangleF.Inflate(r, -1.5f, -1.5f), this.PxF(4)));
    }
}

/// <summary>
/// The side menu: the steps of the setup (a number, a tick once done) or the sections of the settings, the chosen one
/// on a grey pill with an accent bar.
/// </summary>
sealed class SideMenu : Control
{
    public sealed record Item(string Text);

    readonly List<Item> _items = [];
    int _selected, _hover = -1, _done = -1;

    public SideMenu()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Fluent.Window;
        Font = Fluent.Body;
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
    }

    /// <summary>Steps (numbers, ticks) instead of sections.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Steps { get; set; }
    /// <summary>Items up to this one are done (steps).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Done { get => _done; set { _done = value; Invalidate(); } }
    /// <summary>Only items up to this one can be clicked (the steps not reached yet cannot).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Reachable { get; set; } = int.MaxValue;

    public event Action<int>? Picked;

    public void SetItems(IEnumerable<string> items) { _items.Clear(); _items.AddRange(items.Select(t => new Item(t))); Invalidate(); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Selected { get => _selected; set { _selected = value; Invalidate(); } }

    int ItemH => this.Px(38);
    int Gap => this.Px(4);
    Rectangle ItemRect(int i) => new(this.Px(4), this.Px(8) + i * (ItemH + Gap), Width - this.Px(8), ItemH);

    int At(Point p) { for (int i = 0; i < _items.Count; i++) if (ItemRect(i).Contains(p)) return i; return -1; }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location);
        if (h > Reachable) h = -1;
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = At(e.Location);
        if (i >= 0 && i <= Reachable && i != _selected) Picked?.Invoke(i);
        base.OnMouseClick(e);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int to = e.KeyCode switch { Keys.Up => _selected - 1, Keys.Down => _selected + 1, _ => _selected };
        if (to != _selected && to >= 0 && to < _items.Count && to <= Reachable) Picked?.Invoke(to);
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var strong = Fluent.BodyStrong;
        for (int i = 0; i < _items.Count; i++)
        {
            var r = ItemRect(i);
            bool sel = i == _selected;
            if (sel || i == _hover) Fluent.FillRounded(g, r, this.PxF(4), sel ? Fluent.Subtle : Fluent.SubtleHover);
            if (sel)
                Fluent.FillRounded(g, new RectangleF(r.X, r.Y + (r.Height - this.PxF(16)) / 2, this.PxF(3), this.PxF(16)), this.PxF(1.5f), Fluent.Accent);
            int x = r.X + this.Px(14);
            if (Steps)
            {
                float d = this.PxF(20);
                var circle = new RectangleF(x, r.Y + (r.Height - d) / 2, d, d);
                bool done = i <= _done && !sel;
                if (done)
                {
                    using var b = new SolidBrush(Fluent.Success);
                    g.FillEllipse(b, circle);
                    using var w = new Pen(Color.White, this.PxF(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    float cx = circle.X + d / 2, cy = circle.Y + d / 2, u = d / 20;
                    g.DrawLines(w, [new PointF(cx - 4.5f * u, cy + 0.2f * u), new PointF(cx - 1.2f * u, cy + 3.4f * u), new PointF(cx + 4.8f * u, cy - 3.6f * u)]);
                }
                else
                {
                    var c = sel ? Fluent.Accent : Fluent.TextTertiary;
                    using var pen = new Pen(c, this.PxF(1.4f));
                    g.DrawEllipse(pen, RectangleF.Inflate(circle, -0.7f, -0.7f));
                    using var f = new Font(Font.FontFamily, 8f);
                    TextRenderer.DrawText(g, (i + 1).ToString(), f, Rectangle.Round(circle), c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                x += (int)d + this.Px(12);
            }
            var tr = new Rectangle(x, r.Y, r.Right - x - this.Px(8), r.Height);
            var color = Steps && i > Reachable ? Fluent.TextSecondary : Fluent.Text;
            TextRenderer.DrawText(g, _items[i].Text, sel ? strong : Font, tr, color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues && _selected >= 0 && _selected < _items.Count)
            using (var pen = new Pen(Fluent.Text, 1.5f))
                g.DrawPath(pen, Fluent.Round(RectangleF.Inflate(ItemRect(_selected), -1, -1), this.PxF(4)));
    }
}

/// <summary>A choice drawn as a card: a radio mark, a title and lines under it; the chosen one has an accent border.</summary>
sealed class OptionCard : Card
{
    readonly RadioMark _mark = new();
    bool _checked;

    public Label Title { get; }
    public Label Description { get; }

    public OptionCard(string title, string description)
    {
        ColumnCount = 2;
        ColumnStyles.Clear();
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = new Padding(14, 12, 14, 12);
        Margin = new Padding(0, 0, 6, 6);
        Dock = DockStyle.Fill;
        _mark.Margin = new Padding(0, 2, 10, 0);
        Title = Fluent.Label(title, Fluent.BodyStrong);
        Description = Fluent.Label(description, Fluent.Caption, Fluent.TextSecondary, new Padding(0, 3, 0, 0));
        Controls.Add(_mark, 0, 0);
        Controls.Add(Title, 1, 0);
        Controls.Add(Description, 1, 1);
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        foreach (Control c in new Control[] { _mark, Title, Description }) c.Click += (_, _) => Pick();
        AccessibleRole = AccessibleRole.RadioButton;
        AccessibleName = title;
    }

    /// <summary>Another row inside the card (below the lines), e.g. the inputs of "My own".</summary>
    public void AddBelow(Control c)
    {
        RowCount = Math.Max(RowCount, 2) + 1;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 1, RowCount - 1);
    }

    public event Action<OptionCard>? Chosen;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            _checked = value;
            _mark.Checked = value;
            Border = value ? Fluent.Accent : Fluent.Stroke;
            BorderWidth = value ? 2 : 1;
            AccessibleDescription = value ? "selected" : "";
            Invalidate();
        }
    }

    void Pick() { if (!_checked) Chosen?.Invoke(this); Focus(); }

    protected override void OnClick(EventArgs e) { Pick(); base.OnClick(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter) Pick();
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Fluent.Text, 1.5f) { DashStyle = DashStyle.Dot })
                e.Graphics.DrawPath(pen, Fluent.Round(new RectangleF(3, 3, Width - 6, Height - 6), this.PxF(4)));
    }

    sealed class RadioMark : Control
    {
        bool _on;
        public RadioMark()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Transparent;
            Size = new Size(18, 18);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Size = new Size(this.Px(18), this.Px(18)); }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Checked { get => _on; set { _on = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(Width, Height) - 1;
            var r = new RectangleF(0.5f, 0.5f, s, s);
            if (_on)
            {
                using var b = new SolidBrush(Fluent.Accent);
                g.FillEllipse(b, r);
                using var w = new SolidBrush(Color.White);
                float k = s * 0.42f;
                g.FillEllipse(w, r.X + (s - k) / 2, r.Y + (s - k) / 2, k, k);
            }
            else
            {
                using var pen = new Pen(Fluent.TextSecondary, this.PxF(1.2f));
                g.DrawEllipse(pen, RectangleF.Inflate(r, -0.6f, -0.6f));
            }
        }
    }
}

/// <summary>
/// The devices as line drawings: the Van Rysel D500 trainer from the side, a Zwift Click v2 puck (a rounded diamond: the
/// right one with its four buttons, the left one with its round pad), and the app (a screen: MyWhoosh).
/// </summary>
sealed class DeviceIcon : Control
{
    public enum Shape { Trainer, RightClick, LeftClick, App }

    public DeviceIcon(Shape shape)
    {
        Kind = shape;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.Transparent;
        Size = new Size(32, 32);
    }

    public Shape Kind { get; }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Size = new Size(this.Px(32), this.Px(32)); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Draw(e.Graphics, Kind, new RectangleF(0, 0, Width, Width), Fluent.Text, 1.6f * Width / 32f);
    }

    /// <summary>One device in a square box (drawn on a grid of 32 × 32) with the given colour and line width.</summary>
    public static void Draw(Graphics g, Shape shape, RectangleF box, Color color, float lineWidth)
    {
        float u = box.Width / 32f;
        PointF P(float x, float y) => new(box.X + x * u, box.Y + y * u);
        RectangleF Circle(float x, float y, float r) => new(box.X + (x - r) * u, box.Y + (y - r) * u, 2 * r * u, 2 * r * u);
        using var pen = new Pen(color, lineWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(color);
        switch (shape)
        {
            case Shape.Trainer:
            {
                // the D500 from the side: the arm from the front foot up to the round cover of the drive with the cog
                // in its middle, and the leg from there down to the back foot
                PointF c = P(19.5f, 9.5f);
                float r = 7 * u;
                PointF foot = P(6, 27), top = P(15.4f, 14.8f);
                using (var arm = new Pen(color, lineWidth * 2.3f) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
                    g.DrawLine(arm, foot, top);
                g.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);
                g.FillEllipse(fill, Circle(19.5f, 9.5f, 2.6f));
                using (var leg = new Pen(color, lineWidth * 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(leg, P(22.65f, 15.8f), P(27, 27.5f));
                g.DrawLine(pen, P(3, 28.5f), P(9, 28.5f));
                g.DrawLine(pen, P(24, 28.5f), P(30, 28.5f));
                break;
            }
            case Shape.App:
                using (var path = Fluent.Round(new RectangleF(box.X + 3 * u, box.Y + 6 * u, 26 * u, 17 * u), 3 * u)) g.DrawPath(pen, path);
                g.DrawLine(pen, P(16, 23), P(16, 27.5f));
                g.DrawLine(pen, P(10, 27.5f), P(22, 27.5f));
                break;
            default:
            {
                // a rounded square turned into a diamond
                using (var body = Fluent.Round(new RectangleF(box.X + 6.5f * u, box.Y + 6.5f * u, 19 * u, 19 * u), 5.5f * u))
                using (var turn = new Matrix())
                {
                    turn.RotateAt(45, P(16, 16));
                    body.Transform(turn);
                    g.DrawPath(pen, body);
                }
                if (shape == Shape.RightClick)
                    // Y, Z, A, B in a diamond
                    foreach (var (x, y) in new[] { (16f, 10.6f), (10.6f, 16f), (21.4f, 16f), (16f, 21.4f) })
                        g.FillEllipse(fill, Circle(x, y, 2.1f));
                else
                    // the round pad of the arrows
                    g.DrawEllipse(pen, Circle(16, 16, 5.6f));
                break;
            }
        }
    }
}
