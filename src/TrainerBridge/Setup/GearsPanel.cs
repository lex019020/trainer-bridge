using System.ComponentModel;
using System.Drawing.Drawing2D;
using TrainerBridge.Core;

namespace TrainerBridge.Setup;

/// <summary>
/// Choosing the gears in plain terms (the setup wizard and the tray's Gears window): three tables and one of your own,
/// each with what it means on the bike for your weight; holding to keep shifting, smooth shifts and the start gear.
/// </summary>
sealed class GearsPanel : UserControl
{
    sealed record Option(GearPreset Preset, string Title, RadioButton Radio, Label Note);

    readonly BridgeConfig _cfg;
    readonly List<Option> _options = [];
    readonly NumericUpDown _easiest, _hardest, _start;
    readonly ComboBox _steps;
    readonly CheckBox _repeat, _smooth;
    readonly Label _startNote, _heading;
    readonly GearStrip _strip = new();
    readonly TableLayoutPanel _grid;
    double _massKg;
    int _autoStart;
    bool _loading = true;

    static readonly (string Text, double Percent)[] StepChoices = [("fine (about 6 %)", 6), ("normal (about 9 %)", 9), ("coarse (about 12 %)", 12)];

    public GearsPanel(BridgeConfig cfg, double massKg)
    {
        _cfg = cfg;
        _massKg = massKg;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        _grid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, Margin = Padding.Empty };
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        if (cfg.OwnRatios)
            Add(Note($"config.json has its own list of ratios (GearRatios, {cfg.GearRatios.Length} gears): it is used, the " +
                     "choices below are not. Remove GearRatios from config.json to choose here.", top: 0, warn: true));
        AddOption(GearPreset.Zwift, "As in Zwift — 24 gears");
        AddOption(GearPreset.Climbing, "For climbs — 24 gears, easier at the bottom, up to about 40 km/h");
        AddOption(GearPreset.Fine, "Fine steps — 30 gears over the same range as \"For climbs\"");
        AddOption(GearPreset.Custom, "My own");

        _easiest = Number(0.25m, 1.50m, 0.05m, cfg.GearEasiest);
        _hardest = Number(1.50m, 6.00m, 0.10m, cfg.GearHardest);
        _steps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, Margin = new Padding(0, 4, 0, 4) };
        foreach (var s in StepChoices) _steps.Items.Add(s.Text);
        // the step nearest the saved count
        double saved = GearTable.StepPercent(GearTable.Even(cfg.GearEasiest, cfg.GearHardest, cfg.GearCount));
        _steps.SelectedIndex = Array.IndexOf(StepChoices, StepChoices.MinBy(s => Math.Abs(s.Percent - saved)));
        var own = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(24, 0, 0, 6) };
        own.Controls.AddRange([Caption("Easiest"), _easiest, Caption("Hardest"), _hardest, Caption("Steps"), _steps]);
        Add(own);

        _heading = new Label { Text = "The gears", AutoSize = true, Margin = new Padding(0, 10, 0, 2) };
        Add(_heading);
        _strip.Margin = new Padding(0, 2, 0, 4);
        Add(_strip);

        _start = new NumericUpDown { Minimum = 1, Maximum = 60, Width = 70, Margin = new Padding(0, 4, 0, 4) };
        _startNote = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 8, 0, 0) };
        var start = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
        start.Controls.AddRange([Caption("Start in gear"), _start, _startNote]);
        Add(start);
        _repeat = Check($"Hold + or − to keep shifting (after {cfg.GearRepeatDelayMs / 1000.0:0.0#} s, one gear every {cfg.GearRepeatMs / 1000.0:0.0#} s)", cfg.GearRepeat);
        _smooth = Check("Smooth shifts: the resistance changes over about a second, as a real bike speeds up", cfg.ShiftSmoothingS > 0);
        Add(_repeat);
        Add(_smooth);
        Controls.Add(_grid);

        var chosen = _options.FirstOrDefault(o => o.Preset == cfg.Gears) ?? _options[0];
        chosen.Radio.Checked = true;
        foreach (var o in _options) o.Radio.CheckedChanged += (_, _) => { if (o.Radio.Checked) Changed(); };
        _easiest.ValueChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        _hardest.ValueChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        _steps.SelectedIndexChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        _start.ValueChanged += (_, _) => ShowStart();
        _loading = false;
        double[] now = Ratios();
        _autoStart = GearTable.Nearest(now, GearTable.StartRatio);
        _start.Maximum = now.Length;
        _start.Value = Math.Clamp(cfg.StartGear > 0 ? cfg.StartGear : _autoStart, 1, now.Length);
        _strip.Show(now, cfg.GearRatios);   // the start gear's ratio is read from it in Changed
        Changed();
        if (cfg.OwnRatios) foreach (Control c in _grid.Controls) if (c is not Label) c.Enabled = false;
    }

    /// <summary>The rider's weight changed (the wizard's field): the sentences follow.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double MassKg
    {
        get => _massKg;
        set { _massKg = value; Changed(); }
    }

    public GearPreset Preset => _options.First(o => o.Radio.Checked).Preset;

    /// <summary>The table chosen now.</summary>
    public double[] Ratios() => GearTable.For(Preset, (double)_easiest.Value, (double)_hardest.Value, Count());

    int Count() => GearTable.CountFor((double)_easiest.Value, (double)_hardest.Value, StepChoices[Math.Max(0, _steps.SelectedIndex)].Percent);

    /// <summary>The settings to write into config.json (the start gear 0 when it is the automatic one).</summary>
    public Dictionary<string, object?> Values() => new()
    {
        ["Gears"] = Preset,
        ["GearEasiest"] = (double)_easiest.Value,
        ["GearHardest"] = (double)_hardest.Value,
        ["GearCount"] = Count(),
        ["StartGear"] = (int)_start.Value == _autoStart ? 0 : (int)_start.Value,
        ["GearRepeat"] = _repeat.Checked,
        ["ShiftSmoothingS"] = _smooth.Checked ? 1.0 : 0.0,
    };

    /// <summary>The same into the running configuration (then <see cref="BridgeConfig.ApplyGears"/>).</summary>
    public void ApplyTo(BridgeConfig cfg)
    {
        cfg.Gears = Preset;
        cfg.GearEasiest = (double)_easiest.Value;
        cfg.GearHardest = (double)_hardest.Value;
        cfg.GearCount = Count();
        cfg.StartGear = (int)_start.Value == _autoStart ? 0 : (int)_start.Value;
        cfg.GearRepeat = _repeat.Checked;
        cfg.ShiftSmoothingS = _smooth.Checked ? 1.0 : 0.0;
        cfg.ApplyGears();
    }

    void Changed()
    {
        if (_loading) return;
        foreach (var o in _options)
        {
            var table = GearTable.For(o.Preset, (double)_easiest.Value, (double)_hardest.Value, Count());
            o.Note.Text = GearInfo.Describe(table, _massKg, _cfg);
        }
        double[] now = Ratios();
        // the start gear keeps its ratio in the new table
        double startRatio = _strip.Ratios.Count >= _start.Value ? _strip.Ratios[(int)_start.Value - 1] : GearTable.StartRatio;
        bool wasAuto = (int)_start.Value == _autoStart;
        _autoStart = GearTable.Nearest(now, GearTable.StartRatio);
        _start.Maximum = now.Length;
        _start.Value = wasAuto ? _autoStart : GearTable.Nearest(now, startRatio);
        _strip.Show(now, _cfg.GearRatios);
        ShowStart();
    }

    void ShowStart()
    {
        var now = _strip.Ratios;
        if (now.Count == 0) return;
        int g = (int)Math.Clamp(_start.Value, 1, now.Count);
        _startNote.Text = $"ratio {now[g - 1]:0.00}, {GearInfo.SpeedKmh(now[g - 1], 90, _cfg):0} km/h at 90 rpm" +
                          (g == _autoStart ? " (the usual flat gear)" : "");
        _strip.Start = g;
    }

    void Select(GearPreset preset)
    {
        if (_loading) return;
        var o = _options.First(x => x.Preset == preset);
        if (!o.Radio.Checked) o.Radio.Checked = true;
    }

    void AddOption(GearPreset preset, string title)
    {
        var radio = new RadioButton { Text = title, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        var note = Note("", top: 0);
        note.Margin = new Padding(24, 0, 0, 2);
        _options.Add(new Option(preset, title, radio, note));
        Add(radio);
        Add(note);
    }

    void Add(Control c)
    {
        _grid.RowCount++;
        _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.Controls.Add(c, 0, _grid.RowCount - 1);
    }

    /// <summary>Long lines wrap at this width (the wizard's page or the window).</summary>
    public void WrapAt(int width)
    {
        foreach (var o in _options) o.Note.MaximumSize = new Size(Math.Max(200, width - 30), 0);
        foreach (Control c in _grid.Controls)
            if (c is Label { Tag: "wrap" } l) l.MaximumSize = new Size(Math.Max(200, width), 0);
        _strip.Width = Math.Max(300, width - 10);
    }

    static Label Note(string text, int top, bool warn = false) => new()
    {
        Text = text, AutoSize = true, Margin = new Padding(0, top, 0, 2), MaximumSize = new Size(700, 0), Tag = "wrap",
        ForeColor = warn ? Color.FromArgb(160, 90, 0) : SystemColors.GrayText,
    };

    /// <summary>The titles in bold of whatever font the panel gets from its window.</summary>
    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (_heading is null) return;   // (not built yet)
        var bold = new Font(Font, FontStyle.Bold);
        foreach (var o in _options) o.Radio.Font = bold;
        _heading.Font = bold;
    }

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 8, 6, 0) };

    static CheckBox Check(string text, bool on) => new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

    static NumericUpDown Number(decimal min, decimal max, decimal step, double value) => new()
    {
        Minimum = min, Maximum = max, Increment = step, DecimalPlaces = 2, Width = 70, Margin = new Padding(0, 4, 14, 4),
        Value = Math.Clamp((decimal)Math.Round(value, 2), min, max),
    };
}

/// <summary>
/// The gears as ticks on a line (a log scale from 0.4 to 6, so equal steps are equally apart), the start gear marked,
/// and the table in use now as faint ticks under it for comparison.
/// </summary>
sealed class GearStrip : Control
{
    const double Lo = 0.4, Hi = 6.0;
    IReadOnlyList<double> _was = [];
    int _start;

    public IReadOnlyList<double> Ratios { get; private set; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Start { get => _start; set { _start = value; Invalidate(); } }

    public GearStrip()
    {
        DoubleBuffered = true;
        Height = 66;
        Width = 600;
    }

    public void Show(IReadOnlyList<double> ratios, IReadOnlyList<double> inUse)
    {
        Ratios = ratios;
        _was = inUse;
        Invalidate();
    }

    float X(double r) => 8 + (float)((Math.Log(r) - Math.Log(Lo)) / (Math.Log(Hi) - Math.Log(Lo))) * (Width - 16);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);
        using var axis = new Pen(SystemColors.ControlDark, 1);
        using var tick = new Pen(Color.FromArgb(40, 90, 200), 2);
        using var faint = new Pen(Color.FromArgb(150, 150, 150), 2);
        using var start = new SolidBrush(Color.FromArgb(230, 140, 20));
        using var small = new Font(Font.FontFamily, 7.5f);
        float y = 22;
        g.DrawLine(axis, 8, y, Width - 8, y);
        for (int i = 0; i < Ratios.Count; i++)
        {
            float x = X(Ratios[i]);
            g.DrawLine(tick, x, y - 10, x, y + 1);
            if (i + 1 == _start) g.FillEllipse(start, x - 4, y - 18, 8, 8);
        }
        foreach (var r in _was) { float x = X(r); g.DrawLine(faint, x, y + 4, x, y + 10); }
        foreach (var r in new[] { 0.5, 1.0, 2.0, 3.0, 4.0, 5.0 })
        {
            float x = X(r);
            string s = r.ToString("0.#");
            var size = g.MeasureString(s, small);
            g.DrawString(s, small, SystemBrushes.GrayText, x - size.Width / 2, y + 12);
        }
        g.DrawString("← easier", small, SystemBrushes.GrayText, 6, y + 28);
        var harder = g.MeasureString("harder →", small);
        g.DrawString("harder →", small, SystemBrushes.GrayText, Width - 6 - harder.Width, y + 28);
        var legend = "blue: these gears   ● the start gear   grey: the gears in use now";
        var ls = g.MeasureString(legend, small);
        g.DrawString(legend, small, SystemBrushes.GrayText, (Width - ls.Width) / 2, y + 28);
    }
}
