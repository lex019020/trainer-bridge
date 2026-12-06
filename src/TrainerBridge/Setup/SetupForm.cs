using TrainerBridge.Ble;
using TrainerBridge.Core;
using TrainerBridge.Core.Setup;
using TrainerBridge.Platform;
using TrainerBridge.Ui;

namespace TrainerBridge.Setup;

/// <summary>The pages of the setup and of the settings.</summary>
public enum SetupPage { Computer, Devices, Rider, Gears, MyWhoosh }

/// <summary>
/// The setup wizard and the settings window, in the look of Windows 11 and in plain words for people who are not into
/// computers: this computer, the trainer and the Clicks (a Bluetooth scan; the device list and addresses only under
/// "Show details"), the rider, the gears, and MyWhoosh with how Trainer Bridge starts. As a wizard (the first start, the
/// "setup" command) the side menu shows the steps; as the settings window (tray → Settings… / Gears…) it shows the
/// sections and Save. It writes only the settings that differ from the defaults into config.json.
/// </summary>
public sealed class SetupForm : Form
{
    /// <summary>What a settings window did: saved, and whether something saved needs a restart of the bridge.</summary>
    public sealed record Result(bool Saved, bool RestartNeeded);

    readonly BridgeConfig _cfg;
    readonly bool _running, _preview, _settings;
    readonly SideMenu _menu;
    readonly Label _step, _title, _subtitle;
    readonly FluentButton _back, _next, _cancel;
    readonly TableLayoutPanel[] _pages;
    readonly Panel[] _holders;
    readonly List<(Label Label, int Inset)> _wrapped = new();
    int _page, _reached;
    bool _checked;

    // 1: this computer
    readonly SettingsGroup _checks;
    readonly InfoBar _summary;
    readonly FluentButton _recheck;
    readonly ToolTip _tips = new();
    bool _checking;
    /// <summary>
    /// MyWhoosh's app id (saved as MyWhooshLaunch), looked up off the UI thread when the window opens and again by
    /// each "Check again"; the check shows it, Save writes it.
    /// </summary>
    Task<string?>? _myWhoosh;

    // 2: devices
    readonly DeviceScanner? _scanner;
    readonly DeviceScan _scan;
    readonly List<RoleRow> _roles = new();
    readonly Label _searching;
    readonly LinkLabel _details;
    readonly Card _advanced;
    readonly ListView _list;
    readonly Dictionary<ulong, ListViewItem> _rows = new();
    readonly ComboBox _trainer, _click, _leftClick;
    /// <summary>Where the cadence comes from: the trainer, or a power meter or cadence sensor found (never chosen by itself).</summary>
    readonly ComboBox _cadence;
    readonly CheckBox _showAll;
    readonly System.Windows.Forms.Timer _scanTimer = new() { Interval = 500 };
    bool _trainerTouched, _clickTouched, _leftTouched, _syncing, _leftShown;
    int _ticks;

    // 3: rider
    readonly NumericUpDown _mass, _bike;
    readonly ComboBox _corner, _unlock;
    /// <summary>The left Click has to be enabled: the warning and the choice how, shown while a left Click is set up.</summary>
    readonly InfoBar _leftWarn;
    readonly SettingsGroup _unlockGroup;
    /// <summary>What the chosen way means; the developer's address in it is a link that copies it.</summary>
    readonly LinkLabel _unlockText;
    /// <summary>The Zwift launcher chosen here (saved as ZwiftLauncher; empty: found by itself).</summary>
    string _zwiftLauncher;
    readonly ToggleSwitch _readRider, _autoConnect, _launchOffer, _cinema, _cinemaMute;

    // 4: gears
    readonly GearsPanel _gears;

    // 5: MyWhoosh and start
    readonly ToggleSwitch _signIn, _desktop, _startMenu, _installUpdates;

    static readonly string[] MenuItems = ["This computer", "Trainer and Clicks", "About you", "Gears", "MyWhoosh"];

    static readonly (string Title, string Subtitle)[] Titles =
    [
        ("This computer", "A quick check that everything Trainer Bridge needs is here."),
        ("Your trainer and Clicks", "Turn the pedals for a few seconds and press a button on each Click."),
        ("About you", "So that riding feels right."),
        ("Gears", "Which gears “+” and “−” go through, worked out for your weight on a road with no wind."),
        ("MyWhoosh", "A few settings in MyWhoosh, once, and how Trainer Bridge starts."),
    ];

    static readonly (string Value, string Text)[] Corners =
        [("BottomLeft", "Bottom left"), ("BottomRight", "Bottom right"), ("TopLeft", "Top left"), ("TopRight", "Top right")];

    /// <summary>The settings that take effect without a restart (the gears are applied to the running bridge at once).</summary>
    static readonly HashSet<string> LiveKeys = ["Gears", "GearEasiest", "GearHardest", "GearCount", "StartGear", "GearRepeat", "ShiftSmoothingS", "FlatGears", "FlatGearEasiest", "FlatGearHardest", "FlatGearCount", "SprintsInGears", "SprintMinW", "InstallUpdates", "CinemaMode", "CinemaMute"];

    sealed record Choice(string Address, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>One device on the second page: what it is, whether it was found, and "Use" for the Clicks.</summary>
    sealed class RoleRow
    {
        public required ComboBox Box;
        public required DeviceKind Kind;
        public required string WakeHint;
        public required Glyph Glyph;
        public required Label Pill, Status;
        public ToggleSwitch? Use;
    }

    /// <summary>Shows the wizard; true when the settings were saved.</summary>
    public static bool Run(BridgeConfig cfg, bool running, IWin32Window? owner = null)
    {
        using var form = new SetupForm(cfg, running);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>Shows the settings window at a page; on Save the gears go into <paramref name="cfg"/> (the caller applies them).</summary>
    public static Result RunSettings(BridgeConfig cfg, SetupPage page, IWin32Window? owner = null)
    {
        using var form = new SetupForm(cfg, running: true, settings: true, start: page);
        if (form.ShowDialog(owner) != DialogResult.OK) return new Result(false, false);
        form._gears.ApplyTo(cfg);
        cfg.InstallUpdates = form._installUpdates.Checked;
        cfg.CinemaMode = form._cinema.Checked;
        cfg.CinemaMute = form._cinemaMute.Checked;
        return new Result(true, form.RestartNeeded);
    }

    bool RestartNeeded { get; set; }

    public SetupForm(BridgeConfig cfg, bool running, bool preview = false, bool settings = false, SetupPage start = SetupPage.Computer)
    {
        _cfg = cfg;
        _zwiftLauncher = cfg.ZwiftLauncher;
        _running = running;
        _preview = preview;
        _settings = settings;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Fluent.Body;
        BackColor = Fluent.Window;
        Text = settings ? "Trainer Bridge — Settings" : "Trainer Bridge setup";
        Icon = AppIcon.Icon;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 720);
        MinimumSize = new Size(780, 540);

        // the side menu
        var side = new Panel { Dock = DockStyle.Left, Width = 248, Padding = new Padding(8, 4, 8, 8), BackColor = Fluent.Window };
        _menu = new SideMenu { Dock = DockStyle.Fill, Steps = !settings };
        _menu.SetItems(MenuItems);
        _menu.Picked += Pick;
        side.Controls.Add(_menu);

        // the content: a rounded layer with a header, the pages and the buttons
        var layer = new LayerPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 8, 8), BackColor = Fluent.Window };
        host.Controls.Add(layer);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Color.Transparent, Padding = new Padding(32, 26, 32, 10),
        };
        _step = Fluent.Label("", Fluent.Caption, Fluent.TextSecondary);
        _title = Fluent.Label("", Fluent.Title, margin: new Padding(0, 0, 0, 2));
        _subtitle = Fluent.Label("", Fluent.Body, Fluent.TextSecondary);
        header.Controls.Add(_step);
        header.Controls.Add(_title);
        header.Controls.Add(_subtitle);
        _step.Visible = !settings;

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 4, BackColor = Color.Transparent, Padding = new Padding(32, 12, 32, 20),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _cancel = new FluentButton("Cancel") { DialogResult = DialogResult.Cancel, Margin = Padding.Empty };
        _back = new FluentButton("Back");
        _next = new FluentButton(settings ? "Save" : "Next", accent: true);
        footer.Controls.Add(_cancel, settings ? 2 : 0, 0);
        if (!settings) footer.Controls.Add(_back, 2, 0);
        footer.Controls.Add(_next, 3, 0);
        _next.Click += (_, _) => Next();
        _back.Click += (_, _) => ShowPage(_page - 1);
        CancelButton = _cancel;
        AcceptButton = null;

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        _pages = new TableLayoutPanel[5];
        _holders = new Panel[5];
        for (int i = 0; i < 5; i++)
        {
            (_holders[i], _pages[i]) = Page();
            body.Controls.Add(_holders[i]);
        }
        layer.Controls.Add(body);
        layer.Controls.Add(footer);
        layer.Controls.Add(header);

        // 1: this computer
        var p1 = _pages[0];
        p1.Controls.Add(Wrapped("Trainer Bridge lets MyWhoosh control your smart trainer and adds gears to the Zwift Click. " +
            "First, a quick look at this computer.", margin: new Padding(0, 0, 0, 12)));
        _summary = new InfoBar("Checking…", GlyphKind.Info) { Margin = new Padding(0, 0, 0, 12) };
        _wrapped.Add((_summary.Message, 60));
        p1.Controls.Add(_summary);
        _checks = new SettingsGroup { Margin = new Padding(0, 0, 0, 10) };
        p1.Controls.Add(_checks);
        _recheck = new FluentButton("Check again") { Margin = Padding.Empty };
        _recheck.Click += async (_, _) => await RunChecks();
        if (!preview) _myWhoosh = Task.Run(SystemChecks.FindMyWhoosh);
        p1.Controls.Add(_recheck);

        // 2: devices
        var p2 = _pages[1];
        _scan = new DeviceScan();
        if (!preview)
        {
            _scanner = new DeviceScanner();
            _scan = _scanner.Scan;
        }
        _trainer = Box();
        _click = Box();
        _leftClick = Box();
        AddRole(p2, "Trainer", DeviceIcon.Shape.Trainer, _trainer, DeviceKind.Trainer,
            "Not found yet. Turn the pedals for a few seconds to wake it up.", canSkip: false);
        AddRole(p2, "Right Click", DeviceIcon.Shape.RightClick, _click, DeviceKind.ClickRight,
            "Not found yet. Press any button on the right Click.", canSkip: true);
        AddRole(p2, "Left Click (optional)", DeviceIcon.Shape.LeftClick, _leftClick, DeviceKind.ClickLeft,
            "Optional. To add it, press any button on the left Click.", canSkip: true);
        _searching = Fluent.Label("", Fluent.Caption, Fluent.TextSecondary, new Padding(2, 2, 0, 10));
        p2.Controls.Add(_searching);
        var hint = new InfoBar("Everything works with the right Click alone; on its own it is restarted every 50 s so that it does not " +
            "fall asleep. The left one adds menu arrows, steering and an easier gear, and once it is enabled both work without restarts.")
        {
            Margin = new Padding(0, 0, 0, 8),
        };
        _wrapped.Add((hint.Message, 60));
        p2.Controls.Add(hint);
        // the left Click works for about 50 s after each connection unless it was enabled: say so, and how to enable it
        _leftWarn = new InfoBar(ClickUnlockChoice.Warning, GlyphKind.Warning) { Margin = new Padding(0, 0, 0, 4), Visible = false };
        _wrapped.Add((_leftWarn.Message, 60));
        p2.Controls.Add(_leftWarn);
        _unlock = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Font = Fluent.Body };
        foreach (var u in ClickUnlockChoice.Order) _unlock.Items.Add(ClickUnlockChoice.Title(u));
        _unlock.SelectedIndex = Math.Max(0, Array.IndexOf(ClickUnlockChoice.Order, cfg.ClickUnlockBy));
        _unlockGroup = new SettingsGroup { Margin = new Padding(0, 0, 0, 8), Visible = false };
        var unlockRow = _unlockGroup.AddRow("Enable the left Click", "", _unlock);
        var plain = unlockRow.Description!;
        _unlockText = new LinkLabel
        {
            AutoSize = true, BackColor = Color.Transparent, Font = plain.Font, ForeColor = plain.ForeColor, Margin = plain.Margin,
            UseMnemonic = false, LinkColor = Fluent.Accent, ActiveLinkColor = Fluent.AccentPressed, VisitedLinkColor = Fluent.Accent,
            LinkBehavior = LinkBehavior.HoverUnderline,
        };
        var holder = plain.Parent!;
        int at = holder.Controls.GetChildIndex(plain);
        holder.Controls.Remove(plain);
        plain.Dispose();
        holder.Controls.Add(_unlockText);
        holder.Controls.SetChildIndex(_unlockText, at);
        _unlockText.LinkClicked += (_, e) =>
        {
            switch (e.Link?.LinkData)
            {
                case "folder": OpenBridgeFolder(); break;
                // (back in the window Zwift is looked for again)
                case "zwift-install": _zwiftStale = true; InstallZwift(); break;
                case "zwift-download": _zwiftStale = true; OpenUrl(ZwiftInstall.DownloadUrl); break;
                case "zwift-choose": ChooseZwift(); break;
                default: CopyContact(); break;
            }
        };
        _wrapped.Add((_unlockText, 330));
        p2.Controls.Add(_unlockGroup);
        _cadence = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 280, Font = Fluent.Body };
        _cadence.Items.Add(new Choice("", "From the trainer"));
        if (cfg.CadenceAddress.Length > 0) Select(_cadence, new Choice(Norm(cfg.CadenceAddress), $"{Norm(cfg.CadenceAddress)}  (chosen earlier)"));
        else _cadence.SelectedIndex = 0;
        var cadenceGroup = new SettingsGroup { Margin = new Padding(0, 0, 0, 8) };
        var cadenceRow = cadenceGroup.AddRow("Cadence", "for MyWhoosh and the gears: the trainer's, or the crank turns of a power meter or a cadence " +
            "sensor on the bike: found when it is awake, or type its address. A power meter chosen here sends its power through the " +
            "bridge too: MyWhoosh cannot pair it then", _cadence);
        _wrapped.Add((cadenceRow.Description!, 350));
        p2.Controls.Add(cadenceGroup);
        _unlock.SelectedIndexChanged += (_, _) => { ExplainUnlock(); Wrap(); };
        ExplainUnlock();
        p2.Controls.Add(Wrapped(running
            ? "Devices Trainer Bridge is using right now stay asleep or connected and are kept as they are."
            : "If a device does not show up, make sure MyWhoosh or another app is not connected to it.",
            Fluent.Caption, Fluent.TextSecondary, new Padding(2, 0, 0, 10)));
        _details = Fluent.Link("Show details (all devices, signal, addresses)", new Padding(0, 0, 0, 8));
        p2.Controls.Add(_details);

        // the details: the device list and the boxes (for typing an address or picking among several)
        _advanced = new Card { Visible = false, Padding = new Padding(12, 10, 12, 12) };
        _list = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Top,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = new Padding(0, 0, 0, 6), Height = 170, BorderStyle = BorderStyle.None,
            Font = Fluent.Body,
        };
        _list.Columns.Add("Device", 200);
        _list.Columns.Add("Name", 180);
        _list.Columns.Add("Address", 150);
        _list.Columns.Add("Signal", 80, HorizontalAlignment.Right);
        _list.DoubleClick += (_, _) => TakeFromList();
        _advanced.Add(_list);
        _showAll = new CheckBox { Text = "Show every Bluetooth device", AutoSize = true, Margin = new Padding(0, 0, 0, 6), BackColor = Color.Transparent };
        _showAll.CheckedChanged += (_, _) => { _list.Items.Clear(); _rows.Clear(); RefreshDevices(); };
        _advanced.Add(_showAll);
        var pick = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 6) };
        pick.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pick.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (label, box) in new[] { ("Trainer", _trainer), ("Right Click", _click), ("Left Click", _leftClick) })
        {
            int row = pick.RowCount++;
            pick.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pick.Controls.Add(Fluent.Label(label, margin: new Padding(0, 7, 16, 0)), 0, row);
            pick.Controls.Add(box, 1, row);
        }
        _advanced.Add(pick);
        var detailsNote = _advanced.Add(Fluent.Label("Double-click a device in the list to choose it, or type its address. Until the left " +
            "Click is enabled, Trainer Bridge restarts both Clicks about once a minute (a few seconds without presses each time).",
            Fluent.Caption, Fluent.TextSecondary));
        _wrapped.Add((detailsNote, 30));
        p2.Controls.Add(_advanced);
        _details.LinkClicked += (_, _) =>
        {
            _advanced.Visible = !_advanced.Visible;
            _details.Text = _advanced.Visible ? "Hide details" : "Show details (all devices, signal, addresses)";
            Wrap();
        };

        _trainer.TextUpdate += (_, _) => _trainerTouched = true;
        _trainer.SelectionChangeCommitted += (_, _) => { _trainerTouched = true; UpdateRoles(); };
        _click.TextUpdate += (_, _) => _clickTouched = true;
        _click.SelectionChangeCommitted += (_, _) => { _clickTouched = true; UpdateRoles(); };
        _leftClick.TextUpdate += (_, _) => _leftTouched = true;
        _leftClick.SelectionChangeCommitted += (_, _) => { _leftTouched = true; UpdateRoles(); };
        if (cfg.TrainerAddress.Length > 0) Select(_trainer, new Choice(Norm(cfg.TrainerAddress), $"{Norm(cfg.TrainerAddress)}  (chosen earlier)"));
        _click.Items.Add(new Choice("", "None"));
        if (cfg.ClickAddress.Length > 0) Select(_click, new Choice(Norm(cfg.ClickAddress), $"{Norm(cfg.ClickAddress)}  (chosen earlier)"));
        else _click.SelectedIndex = 0;
        _leftClick.Items.Add(new Choice("", "None"));
        if (cfg.LeftClickAddress.Length > 0) Select(_leftClick, new Choice(Norm(cfg.LeftClickAddress), $"{Norm(cfg.LeftClickAddress)}  (chosen earlier)"));
        else _leftClick.SelectedIndex = 0;
        // a Click not set up before is shown as not used in the settings (in the wizard it is looked for)
        if (settings) { _clickTouched = cfg.ClickAddress.Length == 0; _leftTouched = cfg.LeftClickAddress.Length == 0; }
        _scanTimer.Tick += (_, _) => RefreshDevices();

        // 3: rider
        var p3 = _pages[2];
        p3.Controls.Add(Section("You and the bike", top: 0));
        _mass = Number(30, 200, 1, cfg.RiderMassKg);
        _bike = Number(0, 40, 1, cfg.BikeMassKg);
        _corner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Font = Fluent.Body };
        foreach (var c in Corners) _corner.Items.Add(c.Text);
        _corner.SelectedIndex = Math.Max(0, Array.FindIndex(Corners, c => c.Value.Equals(cfg.OverlayCorner, StringComparison.OrdinalIgnoreCase)));
        var you = new SettingsGroup { Margin = new Padding(0, 0, 0, 14) };
        Describe(you.AddRow("Your weight with the bike", "kg — used until Trainer Bridge reads your weight in MyWhoosh", _mass));
        Describe(you.AddRow("Bike weight", "kg — added to your weight from MyWhoosh", _bike));
        Describe(you.AddRow("Gear window", "where the small window with the gear sits over MyWhoosh", _corner));
        _cinema = new ToggleSwitch(cfg.CinemaMode);
        _cinemaMute = new ToggleSwitch(cfg.CinemaMute) { Enabled = cfg.CinemaMode };
        _cinema.CheckedChanged += (_, _) => _cinemaMute.Enabled = _cinema.Checked;
        Describe(you.AddRow("Cinema mode", "a film or a video fills the screen in front of MyWhoosh (VLC, a browser): " +
            "a small badge with the gear in its top left corner instead of the gear window", _cinema));
        Describe(you.AddRow("MyWhoosh quiet in cinema mode", "its sound is off while the film is in front, and on again after it", _cinemaMute));
        p3.Controls.Add(you);
        p3.Controls.Add(Section("Helpers"));
        _readRider = new ToggleSwitch(cfg.ReadRider);
        _autoConnect = new ToggleSwitch(cfg.AutoConnect);
        _launchOffer = new ToggleSwitch(cfg.LaunchOffer);
        var helpers = new SettingsGroup();
        Describe(helpers.AddRow("Use my weight from MyWhoosh", "read from your profile on the home screen and in the pause menu", _readRider));
        Describe(helpers.AddRow("Connect my devices in MyWhoosh for me", "on its device screen: the Clicks' remote and the devices not connected yet", _autoConnect));
        Describe(helpers.AddRow("Start MyWhoosh with a Click button", "when MyWhoosh is not open, a press offers to start it", _launchOffer));
        p3.Controls.Add(helpers);

        // 4: gears
        _gears = new GearsPanel(cfg, cfg.RiderMassKg);
        _mass.ValueChanged += (_, _) => _gears.MassKg = (double)_mass.Value;
        _pages[3].Controls.Add(_gears);

        // 5: MyWhoosh and start
        var p5 = _pages[4];
        p5.Controls.Add(Section("In MyWhoosh, once", top: 0));
        var steps = new Card { Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 14) };
        string[] todo =
        [
            "Open Settings → Equipment and set  Virtual Shifting  Off,  Direct Connect  On,  Auto Connect  On.",
            "On the same page press  Reset H/W Save Data,  so that MyWhoosh forgets your trainer: from now on Trainer Bridge talks to it.",
            "On MyWhoosh's device screen choose  Trainer Bridge  for Trainer, Power and Cadence. (With \"Connect my devices in MyWhoosh " +
            "for me\" on, Trainer Bridge does this for you.)",
            "A heart rate strap or a power meter on the bike: connect them in MyWhoosh as usual.",
        ];
        for (int i = 0; i < todo.Length; i++)
        {
            var line = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, BackColor = Color.Transparent, Margin = new Padding(0, i == 0 ? 0 : 10, 0, 0) };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            line.Controls.Add(new Glyph { Kind = GlyphKind.Number, Number = (i + 1).ToString(), Tint = Fluent.Accent, Margin = new Padding(0, 1, 12, 0) }, 0, 0);
            var text = Fluent.Label(todo[i]);
            _wrapped.Add((text, 70));
            line.Controls.Add(text, 1, 0);
            steps.Add(line);
        }
        p5.Controls.Add(steps);
        p5.Controls.Add(Section("Trainer Bridge"));
        _signIn = new ToggleSwitch(preview || Autostart.AtSignIn);
        _desktop = new ToggleSwitch(preview || Autostart.HasShortcut(Autostart.DesktopShortcut));
        _startMenu = new ToggleSwitch(preview || Autostart.HasShortcut(Autostart.StartMenuShortcut));
        var startup = new SettingsGroup { Margin = new Padding(0, 0, 0, 12) };
        Describe(startup.AddRow("Start Trainer Bridge when Windows starts", "it waits in the tray next to the clock", _signIn));
        Describe(startup.AddRow("Shortcut on the desktop", null, _desktop));
        Describe(startup.AddRow("Shortcut in the Start menu", null, _startMenu));
        _installUpdates = new ToggleSwitch(cfg.InstallUpdates);
        Describe(startup.AddRow("Install updates by themselves",
            $"new versions from GitHub, while no ride is on; off: the menu next to the clock offers them · this is {Program.Version}", _installUpdates));
        p5.Controls.Add(startup);
        p5.Controls.Add(Wrapped("You can change all of this later: right-click the Trainer Bridge icon next to the clock and choose Settings.",
            Fluent.Caption, Fluent.TextSecondary));

        Controls.Add(host);
        Controls.Add(side);
        ResumeLayout(true);

        Resize += (_, _) => Wrap();
        Shown += async (_, _) => { Wrap(); if (!_preview && _page == 0) await StartChecks(); };
        FormClosed += (_, _) => { _scanTimer.Stop(); _scanner?.Dispose(); };
        if (settings) _reached = MenuItems.Length - 1;
        ShowPage((int)start);
        if (preview) Seed();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Fluent.BlendTitleBar(this);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitScreen();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // (not in Controls: the form does not dispose them by itself)
            _scanTimer.Dispose();
            _copyBack?.Dispose();
            _tips.Dispose();
            _scanner?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// The window sized so that no page scrolls: as tall as its tallest page (with the left Click's choice shown); if the
    /// screen is not that tall, wider (the gears page then puts SIM and FLAT side by side); on a screen where even that
    /// fills it nearly to the top (1920×1080 at 125 %), maximized, the pages using all of it.
    /// </summary>
    void FitScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        if (FitsAt(Width, area, area.Height)) return;
        int wide = Math.Min(area.Width, this.Px(1360));
        if (wide > Width && FitsAt(wide, area, area.Height * 85 / 100)) return;
        // what the window comes back to from maximized: as wide, as tall as the screen
        Bounds = new Rectangle(area.Left + (area.Width - wide) / 2, area.Top, wide, area.Height);
        if (!_preview) WindowState = FormWindowState.Maximized;
        Wrap();
    }

    /// <summary>At this width: the window grown to its tallest page and centred, if that is no taller than <paramref name="most"/>.</summary>
    bool FitsAt(int width, Rectangle area, int most)
    {
        if (Width != width) Width = width;
        var holder = _holders[_page];
        PerformLayout();
        Wrap();
        _leftWarn.Visible = _unlockGroup.Visible = true;
        int inner = holder.ClientSize.Width - holder.Padding.Horizontal;
        int tallest = _pages.Max(p => p.GetPreferredSize(new Size(inner, 0)).Height) + holder.Padding.Vertical;
        _leftWarn.Visible = _unlockGroup.Visible = _leftShown;
        int need = Math.Max(0, tallest - holder.ClientSize.Height);
        if (Height + need > most) return false;
        Height += need;
        if (StartPosition == FormStartPosition.CenterScreen)
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        Wrap();
        return true;
    }

    // ---- pages

    void Pick(int page)
    {
        if (!_settings && page > _reached) return;
        ShowPage(page);
    }

    void ShowPage(int page)
    {
        _page = Math.Clamp(page, 0, _pages.Length - 1);
        _reached = Math.Max(_reached, _page);
        for (int i = 0; i < _pages.Length; i++) _holders[i].Visible = i == _page;
        _menu.Selected = _page;
        _menu.Reachable = _settings ? int.MaxValue : _reached;
        _menu.Done = _settings ? -1 : _reached - 1;
        _step.Text = $"Step {_page + 1} of {_pages.Length}";
        (_title.Text, _subtitle.Text) = Titles[_page];
        _back.Enabled = _page > 0;
        if (!_settings) _next.Text = _page < _pages.Length - 1 ? "Next" : _running ? "Save" : "Save and start";
        if (_page == 1 && !_preview)
        {
            _scanner?.Start();
            _scanTimer.Start();
            RefreshDevices();
        }
        else
        {
            _scanner?.Stop();
            _scanTimer.Stop();
        }
        if (_page == 0 && !_preview && IsHandleCreated) _ = StartChecks();
        Wrap();
    }

    void Next()
    {
        if ((_page == 1 || _settings) && Address(_trainer) is null)
        {
            if (_settings) ShowPage(1);
            MessageBox.Show(this, "Trainer Bridge hasn't found your trainer yet.\n\nTurn the pedals for a few seconds so it wakes " +
                "up, and wait until it says \"Found\". If it still doesn't show up, make sure MyWhoosh or another app is not " +
                "connected to it.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        foreach (var (box, what) in new[] { (_click, "right Click"), (_leftClick, "left Click") })
            if ((_page == 1 || _settings) && box.Text.Length > 0 && Address(box) is null && box.SelectedIndex != 0)
            {
                if (_settings) { ShowPage(1); _advanced.Visible = true; Wrap(); }
                MessageBox.Show(this, $"What is typed for the {what} is not a Bluetooth address (like CC:0A:DF:01:02:03).", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        if (!_settings && _page < _pages.Length - 1) { ShowPage(_page + 1); return; }
        if (Save()) { DialogResult = DialogResult.OK; Close(); }
    }

    bool Save()
    {
        var values = new Dictionary<string, object?>
        {
            ["TrainerAddress"] = Address(_trainer) ?? "",
            ["ClickAddress"] = Address(_click) ?? "",
            ["LeftClickAddress"] = Address(_leftClick) ?? "",
            ["CadenceAddress"] = Address(_cadence) ?? "",
            ["RiderMassKg"] = (double)_mass.Value,
            ["BikeMassKg"] = (double)_bike.Value,
            ["OverlayCorner"] = Corners[Math.Max(0, _corner.SelectedIndex)].Value,
            ["ReadRider"] = _readRider.Checked,
            ["AutoConnect"] = _autoConnect.Checked,
            ["LaunchOffer"] = _launchOffer.Checked,
            ["CinemaMode"] = _cinema.Checked,
            ["CinemaMute"] = _cinemaMute.Checked,
            ["ClickUnlockBy"] = ClickUnlockChoice.Order[Math.Max(0, _unlock.SelectedIndex)],
            ["ZwiftLauncher"] = _zwiftLauncher,
            ["InstallUpdates"] = _installUpdates.Checked,
        };
        foreach (var (key, value) in _gears.Values()) values[key] = value;
        // (a power meter for the cadence: its power through the bridge too, MyWhoosh cannot pair it then)
        string cadence = (string)values["CadenceAddress"]!;
        bool meter = _scan.OfKind(DeviceKind.PowerMeter).Any(d => DeviceScan.Parse(cadence) == d.Address);
        foreach (var (key, value) in CadenceChoice.PowerFor(_cfg, cadence, meter)) values[key] = value;
        // (looked up off the UI thread; not done yet, seconds after the window opened: the saved one stays)
        if (_myWhoosh is { IsCompletedSuccessfully: true } found)
        {
            if (found.Result is { } aumid) values["MyWhooshLaunch"] = @"shell:AppsFolder\" + aumid;
        }
        else if (_myWhoosh is { IsFaulted: true } failed) Log.Warn($"setup: MyWhoosh not looked up: {failed.Exception?.InnerException?.Message}");
        else if (_myWhoosh is not null) Log.Info("setup: MyWhoosh is still being looked up: MyWhooshLaunch stays as it was");
        RestartNeeded = values.Any(kv => !LiveKeys.Contains(kv.Key) && !ConfigFile.Same(_cfg, kv.Key, kv.Value));
        try
        {
            ConfigFile.Save(BridgeConfig.DefaultPath, values);
            Log.Info($"setup: saved {BridgeConfig.DefaultPath} (trainer {values["TrainerAddress"]}, click {values["ClickAddress"]}, left click {values["LeftClickAddress"]})");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The settings could not be saved: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        var problems = new List<string>();
        Try("start with Windows", () => { if (Autostart.AtSignIn != _signIn.Checked) Autostart.AtSignIn = _signIn.Checked; });
        // (like the sign-in: only a change, so that a save does not rewrite the shortcuts each time)
        foreach (var (what, path, on) in new[] { ("desktop shortcut", Autostart.DesktopShortcut, _desktop.Checked),
            ("Start menu shortcut", Autostart.StartMenuShortcut, _startMenu.Checked) })
            Try(what, () => { if (Autostart.HasShortcut(path) != on) Autostart.SetShortcut(path, on); });
        if (problems.Count > 0)
            MessageBox.Show(this, "Saved, but this did not work:\n" + string.Join("\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;

        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { problems.Add($"{what}: {ex.Message}"); Log.Warn($"setup: {what}: {ex.Message}"); }
        }
    }

    // ---- 1: checks

    Task StartChecks()
    {
        if (_checked) return Task.CompletedTask;
        _checked = true;
        return RunChecks(again: false);
    }

    /// <param name="again">MyWhoosh looked up again (it may be installed now); the first check takes the window's lookup.</param>
    async Task RunChecks(bool again = true)
    {
        if (_checking || IsDisposed) return;
        _checking = true;
        _recheck.Enabled = false;
        FillChecks(null);
        if (again || _myWhoosh is null) _myWhoosh = Task.Run(SystemChecks.FindMyWhoosh);
        // (the window may have been closed while the checks ran: nothing more then)
        try
        {
            var results = await SystemChecks.RunAll(_myWhoosh);
            if (!IsDisposed) FillChecks(results);
        }
        catch (Exception ex) { if (!IsDisposed) FillChecks([new CheckResult("Checks", CheckState.Unknown, "Could not check.", Tech: ex.Message)]); }
        finally { if (!IsDisposed) { _checking = false; _recheck.Enabled = true; } }
    }

    void FillChecks(IReadOnlyList<CheckResult>? results)
    {
        _checks.SuspendLayout();
        foreach (Control c in _checks.Controls.Cast<Control>().ToList()) { _checks.Controls.Remove(c); c.Dispose(); }
        _checks.RowStyles.Clear();
        _checks.RowCount = 0;
        _wrapped.RemoveAll(w => w.Label.IsDisposed);
        if (results is null)
        {
            _summary.Message.Text = "Checking…";
            _summary.Kind = GlyphKind.Info;
            _checks.Visible = false;
        }
        else
        {
            _checks.Visible = true;
            bool good = SystemChecks.AllGood(results);
            _summary.Message.Text = good ? "Everything Trainer Bridge needs is here." : "Fix the items marked with a red cross, then press Check again.";
            _summary.Kind = good ? GlyphKind.Success : GlyphKind.Error;
            foreach (var r in results)
            {
                // a line that only matters for MyWhoosh on another device is shown calmly, not as a warning
                bool calm = r.Optional && r.State is CheckState.Warn;
                var glyph = new Glyph
                {
                    Kind = calm ? GlyphKind.Info : r.State switch
                    {
                        CheckState.Ok => GlyphKind.Success, CheckState.Warn => GlyphKind.Warning, CheckState.Fail => GlyphKind.Error, _ => GlyphKind.Pending,
                    },
                };
                FluentButton? button = null;
                if (r.ActionText is { } label && r.Action is { } action)
                {
                    button = new FluentButton(label);
                    button.Click += async (_, _) =>
                    {
                        button.Enabled = false;
                        try { await action(); } catch (Exception ex) { Log.Warn($"setup: {label}: {ex.Message}"); }
                        if (!IsDisposed) await RunChecks();
                    };
                }
                var row = _checks.AddRow(r.Title, r.Detail, button, glyph);
                if (row.Description is { } d) _wrapped.Add((d, button is null ? 110 : 250));
                if (r.Tech is { } tech) foreach (var c in new Control?[] { glyph, row.Title, row.Description }) if (c is not null) _tips.SetToolTip(c, tech);
            }
        }
        _checks.ResumeLayout(true);
        Wrap();
    }

    // ---- 2: devices

    void AddRole(TableLayoutPanel page, string title, DeviceIcon.Shape shape, ComboBox box, DeviceKind kind, string wakeHint, bool canSkip)
    {
        var glyph = new Glyph { Kind = GlyphKind.Pending, Margin = new Padding(0, 3, 6, 0) };
        var pill = Fluent.Label("", Fluent.Caption, Fluent.TextSecondary, new Padding(0, 2, 0, 0));
        var trailing = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
        trailing.Controls.Add(glyph);
        trailing.Controls.Add(pill);
        ToggleSwitch? use = null;
        if (canSkip)
        {
            use = new ToggleSwitch(true) { Margin = new Padding(18, 0, 0, 0) };
            trailing.Controls.Add(use);
        }
        var card = new SettingsGroup { Margin = new Padding(0, 0, 0, 4) };
        var row = card.AddRow(title, wakeHint, trailing, new DeviceIcon(shape));
        row.Title.Font = Fluent.BodyStrong;
        _wrapped.Add((row.Description!, use is null ? 230 : 330));
        page.Controls.Add(card);
        var role = new RoleRow { Box = box, Kind = kind, WakeHint = wakeHint, Glyph = glyph, Pill = pill, Status = row.Description!, Use = use };
        if (use is not null) use.CheckedChanged += (_, _) => { if (!_syncing) UseOrSkip(role, use.Checked); };
        _roles.Add(role);
    }

    /// <summary>"Use" off: the Click is not used (nothing is saved for it); on: the strongest one found is taken again.</summary>
    void UseOrSkip(RoleRow role, bool use)
    {
        role.Box.SelectedIndex = 0;
        if (role.Box == _click) _clickTouched = !use; else _leftTouched = !use;
        RefreshDevices();
    }

    /// <summary>Each device in words: found (by name), chosen earlier, not used, or how to wake it.</summary>
    void UpdateRoles()
    {
        _syncing = true;
        foreach (var r in _roles)
        {
            string? address = Address(r.Box);
            bool touched = r.Box == _click ? _clickTouched : r.Box == _leftClick ? _leftTouched : _trainerTouched;
            int found = _scan.OfKind(r.Kind).Count;
            string more = found > 1 ? $"  ({found} found: \"Show details\" to pick another)" : "";
            (GlyphKind glyph, string pill, string status, bool use) = address switch
            {
                null or "" when r.Use is not null && touched => (GlyphKind.Off, "Not used", "Not used. Switch it on to look for it.", false),
                null or "" => (GlyphKind.Pending, "Waiting", r.WakeHint, true),
                _ when _scan.Devices.FirstOrDefault(d => d.AddressText == address) is { } seen =>
                    (GlyphKind.Success, "Ready", $"Found: {Friendly(seen)}{more}", true),
                _ => (GlyphKind.Success, "Chosen earlier", "Asleep or already connected — that's fine.", true),
            };
            r.Glyph.Kind = glyph;
            if (r.Pill.Text != pill) r.Pill.Text = pill;
            r.Pill.ForeColor = glyph == GlyphKind.Success ? Fluent.Success : Fluent.TextSecondary;
            if (r.Status.Text != status) r.Status.Text = status;
            if (r.Use is { } u && u.Checked != use) u.Checked = use;
        }
        // (a field, not Visible: Visible reads false while the page is not the one shown)
        _leftShown = Address(_leftClick) is { Length: > 0 };
        _leftWarn.Visible = _unlockGroup.Visible = _leftShown;
        _syncing = false;
        Wrap();
    }

    const string OpenFolder = "Open that folder";
    const string ZwiftInstallLink = "Install Zwift", ZwiftDownloadLink = "zwift.com", ZwiftChooseLink = "Choose ZwiftLauncher.exe",
        ZwiftOtherLink = "Choose another";

    /// <summary>The Zwift launcher as last looked for, and whether winget is there to install it.</summary>
    string? _zwiftFound;
    bool _wingetThere, _zwiftStale = true;
    DateTime _zwiftLookedUtc;
    static readonly TimeSpan ZwiftLookAgain = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether the Zwift app is there: where it was found (another can be chosen), or how to get it: winget installs it
    /// (when Windows has winget), zwift.com/download, or the launcher chosen by hand when it is in a folder of its own.
    /// </summary>
    string ZwiftThere()
    {
        // the window looks again when it is activated (after each message box, alt-tab): from the disk only after
        // Install Zwift / zwift.com / Choose, or every few seconds (Zwift installed some other way)
        if (_zwiftStale || DateTime.UtcNow - _zwiftLookedUtc > ZwiftLookAgain)
        {
            _zwiftFound = WinZwift.FindLauncher(_zwiftLauncher);
            _wingetThere = _zwiftFound is null && WinZwift.Winget() is not null;
            (_zwiftLookedUtc, _zwiftStale) = (DateTime.UtcNow, false);
        }
        if (_zwiftFound is { } found)
            return $" Found in {Path.GetDirectoryName(found)}. {ZwiftOtherLink}.";
        string get = _wingetThere
            ? $"{ZwiftInstallLink} (winget gets it from Zwift's site) or download it from {ZwiftDownloadLink}"
            : $"Download it from {ZwiftDownloadLink}";
        return $" Not found on this computer. {get}. In a folder of its own? {ZwiftChooseLink}.";
    }

    /// <summary>winget installs the Zwift app in a console window of its own; back here the line looks again.</summary>
    void InstallZwift()
    {
        try { WinZwift.InstallWithWinget(); }
        catch (Exception ex)
        {
            Log.Warn($"setup: winget: {ex.Message}");
            OpenUrl(ZwiftInstall.DownloadUrl);
        }
    }

    static void OpenUrl(string url) => Shell.Open(url);

    /// <summary>The Zwift launcher picked by hand (Zwift in a folder of its own); ZwiftApp.exe picked means the launcher next to it.</summary>
    void ChooseZwift()
    {
        var now = WinZwift.FindLauncher(_zwiftLauncher);
        using var dialog = new OpenFileDialog
        {
            Title = "Where is ZwiftLauncher.exe?",
            Filter = $"Zwift launcher|{ZwiftInstall.LauncherName}|Programs|*.exe",
            InitialDirectory = now is not null ? Path.GetDirectoryName(now) : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (ZwiftInstall.LauncherFor(dialog.FileName, File.Exists) is not { } launcher)
        {
            MessageBox.Show(this, $"There is no {ZwiftInstall.LauncherName} there. Trainer Bridge starts Zwift through its launcher, " +
                "which signs in to your account.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // the one found by itself needs no setting (it is found again if Zwift moves)
        _zwiftLauncher = string.Equals(launcher, WinZwift.FindLauncher(null), StringComparison.OrdinalIgnoreCase) ? "" : launcher;
        _zwiftStale = true;
        ExplainUnlock();
        Wrap();
    }

    /// <summary>
    /// What the chosen way to enable the left Click means, and whether its helper or the Zwift app is there; the
    /// developer's address is a link (a click copies it), and so is the bridge's folder while no helper is in it.
    /// </summary>
    void ExplainUnlock(bool copied = false)
    {
        var m = ClickUnlockChoice.Order[Math.Max(0, _unlock.SelectedIndex)];
        string there = m switch
        {
            ClickUnlockMethod.Zwift => ZwiftThere(),
            ClickUnlockMethod.Helper => ClickClient.FindHelper(_cfg.ClickUnlockHelper) is { } h
                ? $" Found: {Path.GetFileName(h)}."
                : $" Not there yet (its name starts with {UnlockHelperFile.Name}). {OpenFolder}.",
            _ => "",
        };
        var text = ClickUnlockChoice.Explain(m) + (copied ? " The address is copied." : there);
        if (_unlockText.Text == text) return;
        _unlockText.Text = text;
        _unlockText.Links.Clear();
        int at = text.IndexOf(ClickUnlockChoice.HelperContact, StringComparison.Ordinal);
        if (at >= 0) _unlockText.Links.Add(at, ClickUnlockChoice.HelperContact.Length, "copy");
        int folder = text.IndexOf(OpenFolder, StringComparison.Ordinal);
        if (folder >= 0) _unlockText.Links.Add(folder, OpenFolder.Length, "folder");
        foreach (var (words, data) in new[] { (ZwiftInstallLink, "zwift-install"), (ZwiftDownloadLink, "zwift-download"),
            (ZwiftChooseLink, "zwift-choose"), (ZwiftOtherLink, "zwift-choose") })
        {
            // (the last time: "Zwift" is in the explanation too, the link words come after it)
            int w = text.LastIndexOf(words, StringComparison.Ordinal);
            if (w >= 0 && m == ClickUnlockMethod.Zwift) _unlockText.Links.Add(w, words.Length, data);
        }
        _tips.SetToolTip(_unlockText, at >= 0 ? "Click the address to copy it" : null);
    }

    /// <summary>The folder TrainerBridge.exe is in, in Explorer (to drop the helper in); back here the line looks again.</summary>
    static void OpenBridgeFolder() => Shell.Open("explorer.exe", $"\"{AppContext.BaseDirectory.TrimEnd('\\')}\"");

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_copyBack is not null || !_unlockGroup.Visible) return;
        ExplainUnlock();
        Wrap();
    }

    System.Windows.Forms.Timer? _copyBack;

    /// <summary>The developer's address to the clipboard; the line says so for a moment.</summary>
    void CopyContact()
    {
        try { Clipboard.SetText(ClickUnlockChoice.HelperContact); }
        catch (Exception ex) { Log.Warn($"setup: copy: {ex.Message}"); return; }
        ExplainUnlock(copied: true);
        Wrap();
        _copyBack?.Dispose();
        var back = _copyBack = new System.Windows.Forms.Timer { Interval = 2500 };
        back.Tick += (_, _) =>
        {
            back.Stop();
            back.Dispose();
            if (_copyBack == back) _copyBack = null;
            if (IsDisposed) return;
            ExplainUnlock();
            Wrap();
        };
        back.Start();
    }

    static string Friendly(SeenDevice d) => d.Kind switch
    {
        DeviceKind.ClickRight => "Zwift Click (right)",
        DeviceKind.ClickLeft => "Zwift Click (left)",
        _ => d.Name.Length > 0 ? d.Name : d.KindText,
    };

    void RefreshDevices()
    {
        var all = _scan.Devices;
        var shown = _showAll.Checked ? all : all.Where(d => d.Kind != DeviceKind.Other).ToList();
        _list.BeginUpdate();
        foreach (var d in shown)
        {
            string kind = d.Kind == DeviceKind.Other ? "" : d.KindText;
            string name = d.Name.Length > 0 ? d.Name : "—";
            string signal = $"{d.Rssi} dBm";
            if (!_rows.TryGetValue(d.Address, out var item))
            {
                item = new ListViewItem([kind, name, d.AddressText, signal]) { Tag = d };
                _rows[d.Address] = item;
                _list.Items.Add(item);
            }
            else
            {
                item.Tag = d;
                if (item.SubItems[0].Text != kind) item.SubItems[0].Text = kind;
                if (item.SubItems[1].Text != name) item.SubItems[1].Text = name;
                if (item.SubItems[3].Text != signal) item.SubItems[3].Text = signal;
            }
        }
        _list.EndUpdate();
        _searching.Text = _preview ? "" : "Looking for devices" + new string('.', 1 + _ticks++ % 3);

        Offer(_trainer, DeviceKind.Trainer, _trainerTouched);
        Offer(_click, DeviceKind.ClickRight, _clickTouched);
        Offer(_leftClick, DeviceKind.ClickLeft, _leftTouched);
        OfferCadence();
        UpdateRoles();
    }

    /// <summary>The power meters and cadence sensors found go into the cadence's box (none is chosen by itself).</summary>
    void OfferCadence()
    {
        foreach (var d in _scan.OfKind(DeviceKind.PowerMeter).Concat(_scan.OfKind(DeviceKind.CadenceSensor)))
        {
            if (_cadence.Items.Cast<Choice>().Any(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase))) continue;
            _cadence.Items.Add(new Choice(d.AddressText, d.Name.Length > 0 ? $"{d.Name}  ({d.KindText})" : $"{d.KindText}  ({d.AddressText})"));
        }
    }

    /// <summary>Devices of the kind go into the box; the strongest is chosen while nothing was chosen by hand.</summary>
    void Offer(ComboBox box, DeviceKind kind, bool touched)
    {
        // one look at the scan: the Bluetooth watcher adds to it meanwhile, and the strongest one must be one put in the box
        var found = _scan.OfKind(kind);
        foreach (var d in found)
        {
            if (box.Items.Cast<Choice>().Any(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase))) continue;
            box.Items.Add(new Choice(d.AddressText, $"{Friendly(d)}  ({d.AddressText})"));
        }
        if (touched || found.OrderByDescending(d => d.Rssi).FirstOrDefault() is not { } best) return;
        bool nothing = box == _click || box == _leftClick ? box.SelectedIndex <= 0 : box.SelectedIndex < 0 && box.Text.Length == 0;
        if (!nothing) return;
        // (in the timer's tick: never throws)
        if (box.Items.Cast<Choice>().FirstOrDefault(c => c.Address.Equals(best.AddressText, StringComparison.OrdinalIgnoreCase)) is { } choice)
            box.SelectedItem = choice;
    }

    void TakeFromList()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not SeenDevice d) return;
        if (d.Kind is DeviceKind.PowerMeter or DeviceKind.CadenceSensor)
        {
            OfferCadence();
            if (_cadence.Items.Cast<Choice>().FirstOrDefault(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase)) is { } found)
                _cadence.SelectedItem = found;
            return;
        }
        var box = d.Kind switch { DeviceKind.Trainer => _trainer, DeviceKind.ClickRight => _click, DeviceKind.ClickLeft => _leftClick, _ => null };
        if (box is null) return;
        var choice = box.Items.Cast<Choice>().FirstOrDefault(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase))
            ?? new Choice(d.AddressText, d.AddressText);
        Select(box, choice);
        if (box == _trainer) _trainerTouched = true;
        else if (box == _leftClick) _leftTouched = true;
        else _clickTouched = true;
        UpdateRoles();
    }

    static string Norm(string address) => DeviceScan.Parse(address) is { } v ? DeviceScan.Format(v) : address.Trim();

    static void Select(ComboBox box, Choice choice)
    {
        if (!box.Items.Contains(choice)) box.Items.Add(choice);
        box.SelectedItem = choice;
    }

    /// <summary>The chosen device's address ("" for "None"), or what was typed if it is an address; null otherwise.</summary>
    static string? Address(ComboBox box)
    {
        if (box.SelectedItem is Choice c && c.Text == box.Text) return c.Address.Length == 0 ? "" : c.Address;
        return DeviceScan.Parse(box.Text) is { } v ? DeviceScan.Format(v) : null;
    }

    static ComboBox Box() => new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3), Font = Fluent.Body };

    // ---- layout helpers

    /// <summary>A page: a column that grows with its content, in a panel that scrolls when the window is small.</summary>
    static (Panel Holder, TableLayoutPanel Page) Page()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            Padding = new Padding(0, 0, 4, 8), GrowStyle = TableLayoutPanelGrowStyle.AddRows, BackColor = Fluent.Layer,
            ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) },
        };
        var holder = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Padding = new Padding(32, 4, 24, 4), BackColor = Fluent.Layer };
        holder.Controls.Add(page);
        return (holder, page);
    }

    Label Section(string text, int top = 8) => Fluent.Label(text, Fluent.BodyStrong, margin: new Padding(0, top, 0, 8));

    void Describe(SettingsGroup.Row row) { if (row.Description is { } d) _wrapped.Add((d, 260)); }

    static NumericUpDown Number(int min, int max, int decimals, double value) => new()
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = 1, Width = 90, Font = Fluent.Body,
        Value = (decimal)Math.Clamp(value, min, max),
    };

    Label Wrapped(string text, Font? font = null, Color? color = null, Padding? margin = null)
    {
        // (wrapped at the designed width from the start: a label wider than the page leaves scroll bars behind)
        var l = Fluent.Label(text, font, color, margin ?? new Padding(0, 0, 0, 8));
        l.MaximumSize = new Size(640, 0);
        _wrapped.Add((l, 0));
        return l;
    }

    /// <summary>Long labels wrap at the page's width, less what sits beside them.</summary>
    void Wrap()
    {
        var page = _pages[_page];
        var holder = _holders[_page];
        int width = holder.ClientSize.Width - holder.Padding.Horizontal - page.Padding.Horizontal - 2;
        if (width < 200) return;
        foreach (var (l, inset) in _wrapped)
            if (!l.IsDisposed) l.MaximumSize = new Size(Math.Max(140, width - this.Px(inset)), 0);
        _gears.WrapAt(width);
        _subtitle.MaximumSize = new Size(Math.Max(200, ClientSize.Width - this.Px(248 + 80)), 0);
        page.PerformLayout();
    }

    /// <summary>The content area: a slightly lighter layer with a rounded border, on the window's grey.</summary>
    sealed class LayerPanel : Panel
    {
        public LayerPanel() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Fluent.Layer; Padding = new Padding(1); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Fluent.Window);
            Fluent.FillRounded(e.Graphics, new RectangleF(0, 0, Width, Height), this.PxF(8), Fluent.Layer, Fluent.Stroke);
        }
    }

    // ---- preview (developer tool: setup-preview, settings-preview)

    void Seed()
    {
        FillChecks(
        [
            new("Bluetooth", CheckState.Ok, "On and ready."),
            new("Apple Bonjour", CheckState.Fail, "MyWhoosh finds Trainer Bridge through this free Apple helper. Install \"Bonjour Print " +
                "Services for Windows\" from Apple's website, then press Check again.", "Get it", () => Task.CompletedTask),
            new("Other trainer apps", CheckState.Ok, "None open."),
            new("MyWhoosh", CheckState.Ok, "Installed."),
            new("Home network", CheckState.Ok, "Connected to \"Home Wi-Fi\".", Optional: true),
            new("Windows Firewall", CheckState.Warn, "Only needed if MyWhoosh runs on a phone, tablet or another computer: let Trainer " +
                "Bridge through. Press Allow; Windows will ask for permission.", "Allow", () => Task.CompletedTask, Optional: true),
        ]);
        var now = DateTime.UtcNow;
        _scan.Seen(0xF8E4E9000001, "D500 V2 12345", DeviceKind.Trainer, -62, now);
        _scan.Seen(0xCC0ADF000001, "Zwift Click", DeviceKind.ClickRight, -55, now);
        _scan.Seen(0xD0A1B2000003, "Power meter 12345", DeviceKind.PowerMeter, -71, now);
        _scan.Seen(0xD0A1B2000004, "Cadence 54321", DeviceKind.CadenceSensor, -75, now);
        _scan.Seen(0x112233445566, "[TV] Living room", DeviceKind.Other, -48, now);
        RefreshDevices();
    }

    /// <summary>Draws every page off screen (the preview commands), one bitmap per page; "details" also draws page 2 with them open.</summary>
    public List<Bitmap> RenderPages(bool withDetails = false, int height = 0, Size? size = null)
    {
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-10000, -10000);
        ShowInTaskbar = false;
        Show();
        if (height > 0) Height = height;   // tall enough to show a long page whole
        if (size is { } s) Size = s;       // a screen's work area: the window as when maximized there
        Application.DoEvents();
        var shots = new List<Bitmap>();
        for (int i = 0; i < _pages.Length + (withDetails ? 1 : 0); i++)
        {
            if (i == _pages.Length) { ShowPage(1); _advanced.Visible = true; }
            else { if (!_settings) _reached = i; ShowPage(i); }
            PerformLayout();
            Application.DoEvents();
            Wrap();
            Application.DoEvents();
            var bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            shots.Add(bmp);
        }
        Close();
        return shots;
    }
}
