using System.ComponentModel;
using System.Drawing.Drawing2D;
using TrainerBridge.Core;
using TrainerBridge.Ui;

namespace TrainerBridge.Setup;

/// <summary>
/// Choosing the gears in plain terms (the setup's and the settings' Gears page): four cards — three tables and one of
/// your own — each with what it means on the bike for your weight, the gears on a line; FLAT's own gears (flat-road,
/// the same, your own) with their line; and the start gear, holding to keep shifting and smooth shifts as settings rows.
/// On a wide page (a full-screen window on a 1080p screen) SIM and FLAT sit side by side, so that the page does not scroll.
/// </summary>
sealed class GearsPanel : TableLayoutPanel
{
    sealed record Option(GearPreset Preset, OptionCard Card);
    sealed record FlatOption(FlatGearPreset Preset, OptionCard Card);

    readonly BridgeConfig _cfg;
    readonly List<Option> _options = [];
    readonly List<FlatOption> _flatOptions = [];
    readonly NumericUpDown _easiest, _hardest, _start, _flatEasiest, _flatHardest, _sprintMin;
    readonly ComboBox _steps, _flatSteps;
    readonly ToggleSwitch _repeat, _smooth, _sprints;
    readonly Label _summary, _flatNote;
    readonly SettingsGroup.Row _startRow, _sprintRow, _sprintMinRow;
    readonly GearStrip _strip = new(), _flatStrip = new() { Legend = "blue: the FLAT gears   grey: the SIM gears" };
    readonly TableLayoutPanel _cards, _flatCards, _simColumn = Column(), _flatColumn = Column();
    readonly Label _flatTitle;
    readonly SettingsGroup _rows = new(), _sprintRows = new();
    readonly InfoBar? _ownBar;
    bool _wide;
    int _rowsAt, _sprintRowsAt;
    double _massKg;

    /// <summary>From this page width on (at 100 %) SIM and FLAT sit side by side.</summary>
    const int WideFrom = 960;
    int _autoStart;
    bool _loading = true;

    static readonly (string Text, double Percent)[] StepChoices = [("fine (about 6 %)", 6), ("normal (about 9 %)", 9), ("coarse (about 12 %)", 12)];
    static readonly (string Text, double Percent)[] FlatStepChoices = [("fine (about 4 %)", 4), ("normal (about 6 %)", 6), ("coarse (about 9 %)", 9)];

    public GearsPanel(BridgeConfig cfg, double massKg)
    {
        _cfg = cfg;
        _massKg = massKg;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        BackColor = Color.Transparent;
        Margin = Padding.Empty;

        if (cfg.OwnRatios)
            _ownBar = new InfoBar($"config.json has its own list of ratios (GearRatios, {cfg.GearRatios.Length} gears): it is used, the " +
                                  "choices below are not. Remove GearRatios from config.json to choose here.", GlyphKind.Warning) { Margin = new Padding(0, 0, 0, 8) };
        Put(_simColumn, Fluent.Label("With climbs (SIM)", Fluent.BodyStrong, null, new Padding(0, 0, 0, 6)));

        _cards = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2,
            BackColor = Color.Transparent, Margin = Padding.Empty,   // (each card keeps 6 px below it)
        };
        _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        AddOption(GearPreset.Zwift, "As in Zwift", 0, 0);
        AddOption(GearPreset.Climbing, "For climbs", 1, 0);
        AddOption(GearPreset.Fine, "Fine steps", 0, 1);
        var own = AddOption(GearPreset.Custom, "My own", 1, 1);
        Put(_simColumn, _cards);

        _easiest = Number(0.25m, 1.50m, 0.05m, cfg.GearEasiest);
        _hardest = Number(1.50m, 6.00m, 0.10m, cfg.GearHardest);
        _steps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(0, 4, 0, 0), Font = Fluent.Body };
        foreach (var s in StepChoices) _steps.Items.Add(s.Text);
        // the step nearest the saved count
        double saved = GearTable.StepPercent(GearTable.Even(cfg.GearEasiest, cfg.GearHardest, cfg.GearCount));
        _steps.SelectedIndex = Array.IndexOf(StepChoices, StepChoices.MinBy(s => Math.Abs(s.Percent - saved)));
        // one under the other: the card is a quarter of the page wide
        var inputs = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 3, BackColor = Color.Transparent, Margin = new Padding(0, 8, 0, 0) };
        inputs.Controls.Add(Caption("Easiest"), 0, 0);
        inputs.Controls.Add(_easiest, 1, 0);
        inputs.Controls.Add(Caption("Hardest"), 0, 1);
        inputs.Controls.Add(_hardest, 1, 1);
        inputs.Controls.Add(Caption("Steps"), 0, 2);
        inputs.Controls.Add(_steps, 1, 2);
        own.AddBelow(inputs);

        var stripCard = new Card { Padding = new Padding(16, 12, 16, 8), Margin = new Padding(0, 0, 0, 6) };
        var head = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, BackColor = Color.Transparent, Margin = Padding.Empty };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        head.Controls.Add(Fluent.Label("The gears", Fluent.BodyStrong), 0, 0);
        _summary = Fluent.Label("", Fluent.Caption, Fluent.TextSecondary, new Padding(0, 3, 0, 0));
        head.Controls.Add(_summary, 1, 0);
        stripCard.Add(head);
        _strip.Margin = new Padding(0, 6, 0, 0);
        stripCard.Add(_strip);
        Put(_simColumn, stripCard);
        _simColumn.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _sprintRowsAt = _simColumn.RowCount++;  // the sprint rows go here when SIM and FLAT sit side by side

        // FLAT: no climbs there, so gears of its own around the cruising gear, up to a sprint
        _flatTitle = Fluent.Label("On a flat road (FLAT)", Fluent.BodyStrong, null, new Padding(0, 12, 0, 0));
        Put(_flatColumn, _flatTitle);
        _flatNote = Fluent.Label("FLAT has no climbs, so it can ride gears of its own: from easy spinning to a sprint, in small steps. " +
                                 "Going between SIM and FLAT keeps the load: the gear nearest the one you ride.",
                                 Fluent.Caption, Fluent.TextSecondary, new Padding(0, 2, 0, 6));
        Put(_flatColumn, _flatNote);
        _flatCards = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2,
            BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 6),
        };
        _flatCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _flatCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        AddFlatOption(FlatGearPreset.FlatRoad, "Flat-road gears", 0, 0);
        AddFlatOption(FlatGearPreset.Same, "The same as in SIM", 1, 0);
        var flatOwn = AddFlatOption(FlatGearPreset.Custom, "My own", 0, 1);
        _flatCards.SetColumnSpan(flatOwn, 2);
        flatOwn.Margin = new Padding(0, 0, 0, 6);
        Put(_flatColumn, _flatCards);

        _flatEasiest = Number(0.50m, 3.00m, 0.05m, cfg.FlatGearEasiest);
        _flatHardest = Number(2.00m, 6.00m, 0.10m, cfg.FlatGearHardest);
        _flatSteps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(0, 4, 0, 0), Font = Fluent.Body };
        foreach (var s in FlatStepChoices) _flatSteps.Items.Add(s.Text);
        double flatSaved = GearTable.StepPercent(GearTable.Even(cfg.FlatGearEasiest, cfg.FlatGearHardest, cfg.FlatGearCount));
        _flatSteps.SelectedIndex = Array.IndexOf(FlatStepChoices, FlatStepChoices.MinBy(s => Math.Abs(s.Percent - flatSaved)));
        var flatInputs = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, RowCount = 1, BackColor = Color.Transparent, Margin = new Padding(0, 8, 0, 0) };
        flatInputs.Controls.Add(Caption("Easiest"), 0, 0);
        flatInputs.Controls.Add(_flatEasiest, 1, 0);
        flatInputs.Controls.Add(Caption("Hardest"), 2, 0);
        flatInputs.Controls.Add(_flatHardest, 3, 0);
        flatInputs.Controls.Add(Caption("Steps"), 4, 0);
        flatInputs.Controls.Add(_flatSteps, 5, 0);
        flatOwn.AddBelow(flatInputs);

        var flatStripCard = new Card { Padding = new Padding(16, 10, 16, 8), Margin = new Padding(0, 0, 0, 6) };
        flatStripCard.Add(_flatStrip);
        Put(_flatColumn, flatStripCard);
        _flatColumn.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _rowsAt = _flatColumn.RowCount++;      // the rows go here when SIM and FLAT sit side by side

        _start =new NumericUpDown { Minimum = 1, Maximum = 60, Width = 72, Font = Fluent.Body };
        _repeat = new ToggleSwitch(cfg.GearRepeat);
        _smooth = new ToggleSwitch(cfg.ShiftSmoothingS > 0);
        _sprints = new ToggleSwitch(cfg.SprintsInGears);
        _sprintMin = new NumericUpDown { Minimum = 100, Maximum = 1500, Increment = 10, Width = 72, Font = Fluent.Body,
            Value = Math.Clamp(cfg.SprintMinW, 100, 1500), Enabled = cfg.SprintsInGears };
        _sprints.CheckedChanged += (_, _) => _sprintMin.Enabled = _sprints.Checked;
        _startRow = _rows.AddRow("Start in gear", "", _start);
        _rows.AddRow("Hold + or − to keep shifting",
            $"after {cfg.GearRepeatDelayMs / 1000.0:0.0#} s, one gear every {cfg.GearRepeatMs / 1000.0:0.0#} s", _repeat);
        _rows.AddRow("Smooth shifts", "the resistance changes over about a second, as a real bike speeds up", _smooth);
        _sprintRow = _sprintRows.AddRow("Sprints in the gears",
            $"in an ERG workout, a target {cfg.SprintJump:0.#}× the one before or more: the FLAT gears, ERG again after it", _sprints);
        _sprintMinRow = _sprintRows.AddRow("A sprint from", "W: the least target that is a sprint (MyWhoosh's, before your intensity)", _sprintMin);
        Arrange(wide: false, px: v => v);   // (before the window scales to the screen: plain numbers)

        var chosen = _options.FirstOrDefault(o => o.Preset == cfg.Gears) ?? _options[0];
        Choose(chosen.Card);
        foreach (var o in _options) o.Card.Chosen += c => { Choose(c); Changed(); };
        _easiest.ValueChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        _hardest.ValueChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        _steps.SelectedIndexChanged += (_, _) => { Select(GearPreset.Custom); Changed(); };
        foreach (Control c in new Control[] { _easiest, _hardest, _steps }) c.Enter += (_, _) => Select(GearPreset.Custom);
        _start.ValueChanged += (_, _) => ShowStart();
        ChooseFlat((_flatOptions.FirstOrDefault(o => o.Preset == cfg.FlatGears) ?? _flatOptions[0]).Card);
        foreach (var o in _flatOptions) o.Card.Chosen += c => { ChooseFlat(c); Changed(); };
        _flatEasiest.ValueChanged += (_, _) => { SelectFlat(FlatGearPreset.Custom); Changed(); };
        _flatHardest.ValueChanged += (_, _) => { SelectFlat(FlatGearPreset.Custom); Changed(); };
        _flatSteps.SelectedIndexChanged += (_, _) => { SelectFlat(FlatGearPreset.Custom); Changed(); };
        foreach (Control c in new Control[] { _flatEasiest, _flatHardest, _flatSteps }) c.Enter += (_, _) => SelectFlat(FlatGearPreset.Custom);
        _loading = false;
        double[] now = Ratios();
        _autoStart = GearTable.Nearest(now, GearTable.StartRatio);
        _start.Maximum = now.Length;
        _start.Value = Math.Clamp(cfg.StartGear > 0 ? cfg.StartGear : _autoStart, 1, now.Length);
        _strip.Show(now, cfg.GearRatios);   // the start gear's ratio is read from it in Changed
        Changed();
        if (cfg.OwnRatios) foreach (Control c in new Control[] { _cards, stripCard, _start }) c.Enabled = false;
    }

    /// <summary>The rider's weight changed (the wizard's field): the sentences follow.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double MassKg
    {
        get => _massKg;
        set { _massKg = value; Changed(); }
    }

    public GearPreset Preset => _options.First(o => o.Card.Checked).Preset;

    /// <summary>The table chosen now.</summary>
    public double[] Ratios() => GearTable.For(Preset, (double)_easiest.Value, (double)_hardest.Value, Count());

    int Count() => GearTable.CountFor((double)_easiest.Value, (double)_hardest.Value, StepChoices[Math.Max(0, _steps.SelectedIndex)].Percent);

    public FlatGearPreset FlatPreset => _flatOptions.First(o => o.Card.Checked).Preset;

    /// <summary>The FLAT table chosen now (with the table above for "the same").</summary>
    public double[] FlatRatios() => GearTable.ForFlat(FlatPreset, Ratios(), (double)_flatEasiest.Value, (double)_flatHardest.Value, FlatCount());

    int FlatCount() => GearTable.CountFor((double)_flatEasiest.Value, (double)_flatHardest.Value, FlatStepChoices[Math.Max(0, _flatSteps.SelectedIndex)].Percent);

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
        ["SprintsInGears"] = _sprints.Checked,
        ["SprintMinW"] = (int)_sprintMin.Value,
        ["FlatGears"] = FlatPreset,
        ["FlatGearEasiest"] = (double)_flatEasiest.Value,
        ["FlatGearHardest"] = (double)_flatHardest.Value,
        ["FlatGearCount"] = FlatCount(),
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
        cfg.SprintsInGears = _sprints.Checked;
        cfg.SprintMinW = (int)_sprintMin.Value;
        cfg.FlatGears = FlatPreset;
        cfg.FlatGearEasiest = (double)_flatEasiest.Value;
        cfg.FlatGearHardest = (double)_flatHardest.Value;
        cfg.FlatGearCount = FlatCount();
        cfg.ApplyGears();
    }

    void Changed()
    {
        if (_loading) return;
        foreach (var o in _options)
        {
            var table = GearTable.For(o.Preset, (double)_easiest.Value, (double)_hardest.Value, Count());
            o.Card.Description.Text = GearInfo.Describe(table, _massKg, _cfg);
        }
        double[] now = Ratios();
        // the start gear keeps its ratio in the new table
        double startRatio = _strip.Ratios.Count >= _start.Value ? _strip.Ratios[(int)_start.Value - 1] : GearTable.StartRatio;
        bool wasAuto = (int)_start.Value == _autoStart;
        _autoStart = GearTable.Nearest(now, GearTable.StartRatio);
        _start.Maximum = now.Length;
        _start.Value = wasAuto ? _autoStart : GearTable.Nearest(now, startRatio);
        _strip.Show(now, _cfg.GearRatios);
        foreach (var o in _flatOptions)
        {
            var table = GearTable.ForFlat(o.Preset, now, (double)_flatEasiest.Value, (double)_flatHardest.Value, FlatCount());
            o.Card.Description.Text = (o.Preset == FlatGearPreset.Same ? "The SIM gears in FLAT too. " : "") + GearInfo.DescribeFlat(table, _massKg, _cfg);
        }
        _flatStrip.Show(FlatRatios(), now);
        ShowStart();
    }

    void ShowStart()
    {
        var now = _strip.Ratios;
        if (now.Count == 0) return;
        int g = (int)Math.Clamp(_start.Value, 1, now.Count);
        _startRow.Description!.Text = $"ratio {now[g - 1]:0.00}, {GearInfo.SpeedKmh(now[g - 1], 90, _cfg):0} km/h at 90 rpm" +
                                      (g == _autoStart ? " — the usual flat gear" : "");
        _summary.Text = $"{now.Count} gears · steps of {GearTable.StepPercent(now):0.#} % · start in gear {g}";
        _strip.Start = g;
    }

    void Choose(OptionCard card) { foreach (var o in _options) o.Card.Checked = o.Card == card; }

    void ChooseFlat(OptionCard card) { foreach (var o in _flatOptions) o.Card.Checked = o.Card == card; }

    void SelectFlat(FlatGearPreset preset)
    {
        if (_loading) return;
        var o = _flatOptions.First(x => x.Preset == preset);
        if (!o.Card.Checked) { ChooseFlat(o.Card); Changed(); }
    }

    OptionCard AddFlatOption(FlatGearPreset preset, string title, int col, int row)
    {
        var card = new OptionCard(title, "");
        card.Margin = new Padding(col == 0 ? 0 : 3, 0, col == 0 ? 3 : 0, 6);
        _flatOptions.Add(new FlatOption(preset, card));
        _flatCards.Controls.Add(card, col, row);
        return card;
    }

    void Select(GearPreset preset)
    {
        if (_loading) return;
        var o = _options.First(x => x.Preset == preset);
        if (!o.Card.Checked) { Choose(o.Card); Changed(); }
    }

    OptionCard AddOption(GearPreset preset, string title, int col, int row)
    {
        var card = new OptionCard(title, "");
        card.Margin = new Padding(col == 0 ? 0 : 3, 0, col == 0 ? 3 : 0, 6);
        _options.Add(new Option(preset, card));
        _cards.Controls.Add(card, col, row);
        return card;
    }

    static TableLayoutPanel Column() => new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 1, BackColor = Color.Transparent,
        Margin = Padding.Empty, GrowStyle = TableLayoutPanelGrowStyle.AddRows, ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) },
    };

    static void Put(TableLayoutPanel table, Control c)
    {
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(c, 0, table.RowCount++);
    }

    /// <summary>
    /// SIM and FLAT one under the other, then the rows; or side by side (<paramref name="wide"/>), the rows under FLAT
    /// (SIM's cards are the taller ones) and the sprint rows under SIM, so that a 1080p screen at 125 % needs no scrolling. The warning, if any, goes across. <paramref name="px"/> turns sizes at 100 %
    /// into this screen's.
    /// </summary>
    void Arrange(bool wide, Func<int, int> px)
    {
        _wide = wide;
        SuspendLayout();
        Controls.Clear();
        RowStyles.Clear();
        ColumnStyles.Clear();
        ColumnCount = wide ? 2 : 1;
        for (int i = 0; i < ColumnCount; i++) ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ColumnCount));
        RowCount = 0;
        if (_ownBar is not null) Across(_ownBar);
        int row = RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(_simColumn, 0, row);
        if (wide)
        {
            Controls.Add(_flatColumn, 1, row);
            _flatColumn.Controls.Add(_rows, 0, _rowsAt);
            _simColumn.Controls.Add(_sprintRows, 0, _sprintRowsAt);
        }
        else
        {
            Across(_flatColumn);
            Across(_rows);
            Across(_sprintRows);
        }
        _simColumn.Margin = new Padding(0, 0, wide ? px(12) : 0, 0);
        _flatColumn.Margin = new Padding(wide ? px(12) : 0, 0, 0, 0);
        _flatTitle.Margin = new Padding(0, wide ? 0 : px(12), 0, 0);
        _rows.Margin = new Padding(0, wide ? px(6) : 0, 0, 0);
        _sprintRows.Margin = new Padding(0, wide ? 0 : px(6), 0, 0);
        ResumeLayout(true);
    }

    void Across(Control c)
    {
        int row = RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(c, 0, row);
        SetColumnSpan(c, ColumnCount);
    }

    /// <summary>Long lines wrap at this width (the page's); from <see cref="WideFrom"/> on SIM and FLAT go side by side.</summary>
    public void WrapAt(int width)
    {
        bool wide = width >= this.Px(WideFrom);
        if (wide != _wide) Arrange(wide, this.Px);
        if (_ownBar is not null) _ownBar.Message.MaximumSize = new Size(Math.Max(200, width - this.Px(60)), 0);
        _startRow.Description!.MaximumSize = new Size(Math.Max(200, width - this.Px(160)), 0);
        if (wide) width = (width - this.Px(24)) / 2;    // each column's
        foreach (var r in new[] { _sprintRow, _sprintMinRow }) r.Description!.MaximumSize = new Size(Math.Max(200, width - this.Px(160)), 0);
        int half = Math.Max(160, width / 2 - this.Px(3 + 28 + 28 + 4));
        foreach (var o in _options) { o.Card.Description.MaximumSize = new Size(half, 0); o.Card.Title.MaximumSize = new Size(half, 0); }
        int whole = Math.Max(300, width - this.Px(28 + 28 + 4));
        foreach (var o in _flatOptions)
        {
            int w = o.Preset == FlatGearPreset.Custom ? whole : half;
            o.Card.Description.MaximumSize = new Size(w, 0);
            o.Card.Title.MaximumSize = new Size(w, 0);
        }
        _flatNote.MaximumSize = new Size(Math.Max(200, width - this.Px(8)), 0);
        _flatStrip.Width = Math.Max(300, width - this.Px(34));
        _strip.Width = Math.Max(300, width - this.Px(34));
    }

    static Label Caption(string text) => Fluent.Label(text, Fluent.Body, Fluent.TextSecondary, new Padding(0, 7, 6, 0));

    static NumericUpDown Number(decimal min, decimal max, decimal step, double value) => new()
    {
        Minimum = min, Maximum = max, Increment = step, DecimalPlaces = 2, Width = 70, Margin = new Padding(0, 4, 14, 0), Font = Fluent.Body,
        Value = Math.Clamp((decimal)Math.Round(value, 2), min, max),
    };
}

/// <summary>
/// The gears as ticks on a line (a log scale from 0.4 to 6, so equal steps are equally apart), the start gear marked,
/// and another table (the one in use now, or SIM's under FLAT's) as grey ticks under it for comparison.
/// </summary>
sealed class GearStrip : Control
{
    const double Lo = 0.4, Hi = 6.0;
    IReadOnlyList<double> _was = [];
    int _start;

    public IReadOnlyList<double> Ratios { get; private set; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Start { get => _start; set { _start = value; Invalidate(); } }

    /// <summary>The line under the strip saying what the colours are.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Legend { get; set; } = "blue: these gears   orange: the start gear   grey: the gears in use now";

    public GearStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 70;
        Width = 600;
        Font = Fluent.Caption;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Height = this.Px(70); }

    public void Show(IReadOnlyList<double> ratios, IReadOnlyList<double> inUse)
    {
        Ratios = ratios;
        _was = inUse;
        Invalidate();
    }

    float X(double r) => this.PxF(6) + (float)((Math.Log(r) - Math.Log(Lo)) / (Math.Log(Hi) - Math.Log(Lo))) * (Width - this.PxF(12));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Fluent.Behind(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float y = this.PxF(24);
        Fluent.FillRounded(g, new RectangleF(this.PxF(6), y - this.PxF(1), Width - this.PxF(12), this.PxF(2)), this.PxF(1), Color.FromArgb(225, 225, 225));
        for (int i = 0; i < Ratios.Count; i++)
        {
            float x = X(Ratios[i]);
            bool start = i + 1 == _start;
            Fluent.FillRounded(g, new RectangleF(x - this.PxF(1.5f), y - this.PxF(start ? 16 : 12), this.PxF(3), this.PxF(start ? 18 : 13)), this.PxF(1.5f),
                start ? Fluent.Orange : Fluent.Accent);
        }
        foreach (var r in _was)
        {
            float x = X(r);
            Fluent.FillRounded(g, new RectangleF(x - this.PxF(1), y + this.PxF(4), this.PxF(2), this.PxF(6)), this.PxF(1), Color.FromArgb(185, 185, 185));
        }
        foreach (var r in new[] { 0.5, 1.0, 2.0, 3.0, 4.0, 5.0 })
        {
            float x = X(r);
            string s = r.ToString("0.#");
            var size = TextRenderer.MeasureText(g, s, Font);
            TextRenderer.DrawText(g, s, Font, new Point((int)(x - size.Width / 2f), (int)(y + this.PxF(12))), Fluent.TextTertiary);
        }
        string left = "← easier", right = "harder →", legend = Legend;
        int ly = (int)(y + this.PxF(30));
        TextRenderer.DrawText(g, left, Font, new Point(0, ly), Fluent.TextTertiary);
        var rs = TextRenderer.MeasureText(g, right, Font);
        TextRenderer.DrawText(g, right, Font, new Point(Width - rs.Width, ly), Fluent.TextTertiary);
        var ls = TextRenderer.MeasureText(g, legend, Font);
        TextRenderer.DrawText(g, legend, Font, new Point((Width - ls.Width) / 2, ly), Fluent.TextTertiary);
    }
}
