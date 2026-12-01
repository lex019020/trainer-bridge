using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Setup;

/// <summary>
/// The setup wizard, in plain words for people who are not into computers: a check of this computer, finding the trainer
/// and the Clicks (a Bluetooth scan; the device list and addresses only under "Show details"), the rider, and MyWhoosh
/// with how Trainer Bridge starts. Shown on the first start (no trainer set) and from the tray menu; it writes only the
/// settings that differ from the defaults into config.json and keeps the rest of the file.
/// </summary>
public sealed class SetupForm : Form
{
    readonly BridgeConfig _cfg;
    readonly bool _running, _preview;
    readonly Label _step, _title, _subtitle;
    readonly Button _back, _next, _cancel;
    readonly TableLayoutPanel[] _pages;
    readonly Panel[] _holders;
    readonly List<Label> _wrapped = new();
    int _page;

    static readonly Color Green = Color.FromArgb(46, 158, 79), Amber = Color.FromArgb(201, 138, 0), Red = Color.FromArgb(200, 55, 45),
        Calm = Color.FromArgb(90, 120, 160);

    // 1: this computer
    readonly TableLayoutPanel _checks;
    readonly List<Label> _checkDetails = new();
    readonly Label _summary;
    readonly Button _recheck;
    readonly ToolTip _tips = new();
    bool _checking;

    // 2: devices
    readonly DeviceScanner? _scanner;
    readonly DeviceScan _scan;
    readonly List<RoleRow> _roles = new();
    readonly List<Label> _roleStatus = new();
    readonly Label _searching;
    readonly CheckBox _details;
    readonly TableLayoutPanel _advanced;
    readonly ListView _list;
    readonly Dictionary<ulong, ListViewItem> _rows = new();
    readonly ComboBox _trainer, _click, _leftClick;
    readonly CheckBox _showAll;
    readonly System.Windows.Forms.Timer _scanTimer = new() { Interval = 500 };
    bool _trainerTouched, _clickTouched, _leftTouched;
    int _ticks;

    // 3: rider
    readonly NumericUpDown _mass, _bike;
    readonly GearsPanel _gears;
    readonly ComboBox _corner;
    readonly CheckBox _readRider, _autoConnect, _launchOffer;

    // 4: MyWhoosh and start
    readonly CheckBox _signIn, _desktop, _startMenu;

    static readonly (string Title, string Subtitle)[] Titles =
    [
        ("This computer", "A quick check that everything Trainer Bridge needs is here."),
        ("Your trainer and Clicks", "Trainer Bridge finds them over Bluetooth."),
        ("About you", "So that riding feels right."),
        ("MyWhoosh", "A few settings in MyWhoosh, once."),
    ];

    static readonly (string Value, string Text)[] Corners =
        [("BottomLeft", "Bottom left"), ("BottomRight", "Bottom right"), ("TopLeft", "Top left"), ("TopRight", "Top right")];

    sealed record Choice(string Address, string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>One device on the second page: what it is, whether it was found, and "Don't use" / "Use" for the Clicks.</summary>
    sealed class RoleRow
    {
        public required ComboBox Box;
        public required DeviceKind Kind;
        public required string WakeHint;
        public required Label Icon, Status;
        public Button? Action;
    }

    /// <summary>Shows the wizard; true when the settings were saved.</summary>
    public static bool Run(BridgeConfig cfg, bool running, IWin32Window? owner = null)
    {
        using var form = new SetupForm(cfg, running);
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    public SetupForm(BridgeConfig cfg, bool running, bool preview = false)
    {
        _cfg = cfg;
        _running = running;
        _preview = preview;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        Text = "Trainer Bridge setup";
        Icon = SystemIcons.Application;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(820, 680);
        MinimumSize = new Size(640, 500);
        MaximizeBox = false;

        // header
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = SystemColors.Window,
            Padding = new Padding(20, 14, 20, 12),
        };
        _step = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = Padding.Empty };
        _title = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0, 2, 0, 2) };
        _subtitle = new Label { AutoSize = true, Margin = Padding.Empty };
        header.Controls.Add(_step);
        header.Controls.Add(_title);
        header.Controls.Add(_subtitle);
        _wrapped.Add(_subtitle);
        var line = new Label { Dock = DockStyle.Top, Height = 1, BackColor = SystemColors.ControlDark };

        // footer
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(16, 10, 16, 12),
        };
        _cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(96, 34), DialogResult = DialogResult.Cancel };
        _next = new Button { Text = "Next", AutoSize = true, MinimumSize = new Size(120, 34) };
        _back = new Button { Text = "Back", AutoSize = true, MinimumSize = new Size(96, 34) };
        footer.Controls.AddRange([_cancel, _next, _back]);
        _next.Click += (_, _) => Next();
        _back.Click += (_, _) => ShowPage(_page - 1);
        CancelButton = _cancel;

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 14, 12, 4) };
        _pages = new TableLayoutPanel[4];
        _holders = new Panel[4];
        for (int i = 0; i < 4; i++) (_holders[i], _pages[i]) = Page();

        // 1: this computer
        var p1 = _pages[0];
        p1.Controls.Add(Wrapped("Trainer Bridge lets MyWhoosh control your smart trainer and adds gears to the Zwift Click. " +
            "First, a quick look at this computer."));
        _summary = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 0, 2) };
        p1.Controls.Add(_summary);
        _checks = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Margin = new Padding(0, 6, 0, 0) };
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        p1.Controls.Add(_checks);
        _recheck = new Button { Text = "Check again", AutoSize = true, MinimumSize = new Size(120, 32), Margin = new Padding(0, 6, 0, 0) };
        _recheck.Click += async (_, _) => await RunChecks();
        p1.Controls.Add(_recheck);

        // 2: devices
        var p2 = _pages[1];
        _scan = new DeviceScan();
        if (!preview)
        {
            _scanner = new DeviceScanner();
            _scan = _scanner.Scan;
        }
        p2.Controls.Add(Wrapped("Wake up your devices so Trainer Bridge can find them: turn the pedals for a few seconds, and " +
            "press any button on each Click."));
        _trainer = Box();
        _click = Box();
        _leftClick = Box();
        var roles = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Margin = new Padding(0, 10, 0, 0) };
        roles.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        roles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        roles.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AddRole(roles, "Trainer", _trainer, DeviceKind.Trainer, "Not found yet. Turn the pedals for a few seconds to wake it up.", canSkip: false);
        AddRole(roles, "Right Click  (+ and B change gears)", _click, DeviceKind.ClickRight,
            "Not found yet. Press any button on the right Click.", canSkip: true);
        AddRole(roles, "Left Click  (optional: arrows and −)", _leftClick, DeviceKind.ClickLeft,
            "Optional. To add it, press any button on the left Click.", canSkip: true);
        p2.Controls.Add(roles);
        _searching = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 0, 0) };
        p2.Controls.Add(_searching);
        p2.Controls.Add(Wrapped(running
            ? "Devices Trainer Bridge is using right now stay asleep or connected and are kept as they are."
            : "If a device does not show up, make sure MyWhoosh or another app is not connected to it.", gray: true, top: 4));
        _details = new CheckBox { Text = "Show details (all devices, addresses)", AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        p2.Controls.Add(_details);

        // the details: the device list and the boxes, as before (for typing an address or picking among several)
        _advanced = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, Visible = false, Margin = new Padding(0, 4, 0, 0),
            ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) },
        };
        _list = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Top,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = new Padding(0, 4, 0, 4), Height = 150,
        };
        _list.Columns.Add("Device", 230);
        _list.Columns.Add("Name", 180);
        _list.Columns.Add("Address", 150);
        _list.Columns.Add("Signal", 80, HorizontalAlignment.Right);
        _list.DoubleClick += (_, _) => TakeFromList();
        _advanced.Controls.Add(_list);
        _showAll = new CheckBox { Text = "Show every Bluetooth device", AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
        _showAll.CheckedChanged += (_, _) => { _list.Items.Clear(); _rows.Clear(); RefreshDevices(); };
        _advanced.Controls.Add(_showAll);
        var pick = Grid();
        AddRow(pick, "Trainer", _trainer);
        AddRow(pick, "Right Click", _click);
        AddRow(pick, "Left Click", _leftClick);
        _advanced.Controls.Add(pick);
        _advanced.Controls.Add(Wrapped("Double-click a device in the list to choose it, or type its address. The left Click stops " +
            "after about 50 s without the Zwift app, so Trainer Bridge restarts it every 40 s (a few seconds without presses each time).",
            gray: true));
        p2.Controls.Add(_advanced);
        _details.CheckedChanged += (_, _) => { _advanced.Visible = _details.Checked; Wrap(); };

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
        _scanTimer.Tick += (_, _) => RefreshDevices();

        // 3: rider
        var p3 = _pages[2];
        var rider = Grid();
        _mass = Number(30, 200, 1, cfg.RiderMassKg);
        _bike = Number(0, 40, 1, cfg.BikeMassKg);

        _corner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(0, 4, 0, 4) };
        foreach (var c in Corners) _corner.Items.Add(c.Text);
        _corner.SelectedIndex = Math.Max(0, Array.FindIndex(Corners, c => c.Value.Equals(cfg.OverlayCorner, StringComparison.OrdinalIgnoreCase)));
        AddRow(rider, "Your weight with the bike, kg", _mass, "used until Trainer Bridge reads your weight in MyWhoosh");
        AddRow(rider, "Bike weight, kg", _bike, "added to your weight from MyWhoosh");

        AddRow(rider, "Gear display", _corner, "where the small gear window sits on the screen");
        p3.Controls.Add(rider);
        _readRider = Check("Use my weight from MyWhoosh", cfg.ReadRider);
        _autoConnect = Check("Connect my devices in MyWhoosh for me", cfg.AutoConnect);
        _launchOffer = Check("Start MyWhoosh with a Click button when it is not open", cfg.LaunchOffer);
        p3.Controls.AddRange([_readRider, _autoConnect, _launchOffer]);
        p3.Controls.Add(Bold("Gears", top: 18));
        p3.Controls.Add(Wrapped("Which gears \"+\" and \"−\" go through; the numbers are worked out for the weight above. " +
            "You can change this later: right-click the icon next to the clock and choose Gears.", gray: true));
        _gears = new GearsPanel(cfg, cfg.RiderMassKg);
        _mass.ValueChanged += (_, _) => _gears.MassKg = (double)_mass.Value;
        p3.Controls.Add(_gears);

        // 4: MyWhoosh and start
        var p4 = _pages[3];
        p4.Controls.Add(Bold("In MyWhoosh (once)"));
        p4.Controls.Add(Wrapped(
            "1.  Open Settings → Equipment and set:  Virtual Shifting  Off,  Direct Connect  On,  Auto Connect  On.\n\n" +
            "2.  On the same page press  Reset H/W Save Data,  so that MyWhoosh forgets your trainer: from now on Trainer Bridge " +
            "talks to it.\n\n" +
            "3.  On MyWhoosh's device screen choose  Trainer Bridge  for Trainer, Power and Cadence. (With \"Connect my devices in " +
            "MyWhoosh for me\" on, Trainer Bridge does this for you.)\n\n" +
            "4.  A heart rate strap or a power meter on the bike: connect them in MyWhoosh as usual."));
        p4.Controls.Add(Bold("Trainer Bridge", top: 16));
        _signIn = Check("Start Trainer Bridge when Windows starts", preview || Autostart.AtSignIn);
        _desktop = Check("Put a shortcut on the desktop", preview || Autostart.HasShortcut(Autostart.DesktopShortcut));
        _startMenu = Check("Put a shortcut in the Start menu", preview || Autostart.HasShortcut(Autostart.StartMenuShortcut));
        p4.Controls.AddRange([_signIn, _desktop, _startMenu]);
        p4.Controls.Add(Wrapped("You can change all of this later: right-click the Trainer Bridge icon next to the clock and choose Setup.",
            gray: true, top: 16));

        foreach (var h in _holders) body.Controls.Add(h);
        Controls.Add(body);
        Controls.Add(line);
        Controls.Add(header);
        Controls.Add(footer);
        ResumeLayout(true);

        Resize += (_, _) => Wrap();
        Shown += async (_, _) => { Wrap(); if (!_preview) await RunChecks(); };
        FormClosed += (_, _) => { _scanTimer.Stop(); _scanner?.Dispose(); };
        ShowPage(0);
        if (preview) Seed();
    }

    // ---- pages

    void ShowPage(int page)
    {
        _page = Math.Clamp(page, 0, _pages.Length - 1);
        for (int i = 0; i < _pages.Length; i++) _holders[i].Visible = i == _page;
        _step.Text = $"Step {_page + 1} of {_pages.Length}";
        (_title.Text, _subtitle.Text) = Titles[_page];
        _back.Enabled = _page > 0;
        _next.Text = _page < _pages.Length - 1 ? "Next" : _running ? "Save" : "Save and start";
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
        Wrap();
    }

    void Next()
    {
        if (_page == 1 && Address(_trainer) is null)
        {
            MessageBox.Show(this, "Trainer Bridge hasn't found your trainer yet.\n\nTurn the pedals for a few seconds so it wakes " +
                "up, and wait until it says \"Found\". If it still doesn't show up, make sure MyWhoosh or another app is not " +
                "connected to it.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        foreach (var (box, what) in new[] { (_click, "right Click"), (_leftClick, "left Click") })
            if (_page == 1 && box.Text.Length > 0 && Address(box) is null && box.SelectedIndex != 0)
            {
                MessageBox.Show(this, $"What is typed for the {what} is not a Bluetooth address (like CC:0A:DF:01:02:03).", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        if (_page < _pages.Length - 1) { ShowPage(_page + 1); return; }
        if (Save()) { DialogResult = DialogResult.OK; Close(); }
    }

    bool Save()
    {
        var values = new Dictionary<string, object?>
        {
            ["TrainerAddress"] = Address(_trainer) ?? "",
            ["ClickAddress"] = Address(_click) ?? "",
            ["LeftClickAddress"] = Address(_leftClick) ?? "",
            ["RiderMassKg"] = (double)_mass.Value,
            ["BikeMassKg"] = (double)_bike.Value,

            ["OverlayCorner"] = Corners[Math.Max(0, _corner.SelectedIndex)].Value,
            ["ReadRider"] = _readRider.Checked,
            ["AutoConnect"] = _autoConnect.Checked,
            ["LaunchOffer"] = _launchOffer.Checked,
        };
        foreach (var (key, value) in _gears.Values()) values[key] = value;
        try
        {
            if (SystemChecks.FindMyWhoosh() is { } aumid) values["MyWhooshLaunch"] = @"shell:AppsFolder\" + aumid;
        }
        catch (Exception ex) { Log.Warn($"setup: MyWhoosh not looked up: {ex.Message}"); }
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
        Try("desktop shortcut", () => Autostart.SetShortcut(Autostart.DesktopShortcut, _desktop.Checked));
        Try("Start menu shortcut", () => Autostart.SetShortcut(Autostart.StartMenuShortcut, _startMenu.Checked));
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

    async Task RunChecks()
    {
        if (_checking) return;
        _checking = true;
        _recheck.Enabled = false;
        FillChecks(null);
        try { FillChecks(await SystemChecks.RunAll()); }
        catch (Exception ex) { FillChecks([new CheckResult("Checks", CheckState.Unknown, "Could not check.", Tech: ex.Message)]); }
        finally { _checking = false; _recheck.Enabled = true; }
    }

    void FillChecks(IReadOnlyList<CheckResult>? results)
    {
        _checks.SuspendLayout();
        foreach (Control c in _checks.Controls.Cast<Control>().ToList()) { _checks.Controls.Remove(c); c.Dispose(); }
        _checks.RowStyles.Clear();
        _checks.RowCount = 0;
        _checkDetails.Clear();
        if (results is null)
        {
            _summary.Text = "Checking…";
            _summary.ForeColor = SystemColors.GrayText;
        }
        else
        {
            bool good = SystemChecks.AllGood(results);
            _summary.Text = good ? "✔  Everything Trainer Bridge needs is here." : "Fix the items marked ✖, then press Check again.";
            _summary.ForeColor = good ? Green : Red;
            var bold = new Font(Font, FontStyle.Bold);
            foreach (var r in results)
            {
                int row = _checks.RowCount++;
                _checks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                // a line that only matters for MyWhoosh on another device is shown calmly, not as a warning
                bool calm = r.Optional && r.State is CheckState.Warn;
                var icon = new Label
                {
                    Text = calm ? "i" : r.State switch { CheckState.Ok => "✔", CheckState.Warn => "!", CheckState.Fail => "✖", _ => "–" },
                    ForeColor = calm ? Calm : r.State switch
                    {
                        CheckState.Ok => Green, CheckState.Warn => Amber, CheckState.Fail => Red, _ => SystemColors.GrayText,
                    },
                    Font = new Font("Segoe UI Symbol", 13f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 4, 10, 0),
                    MinimumSize = new Size(24, 0), TextAlign = ContentAlignment.TopCenter,
                };
                var text = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8),
                };
                var title = new Label { Text = r.Title, Font = bold, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
                var detail = new Label { Text = r.Detail, AutoSize = true, Margin = new Padding(0, 1, 0, 0) };
                if (calm) detail.ForeColor = SystemColors.GrayText;
                text.Controls.Add(title);
                text.Controls.Add(detail);
                if (r.Tech is { } tech) foreach (var c in new Control[] { icon, title, detail }) _tips.SetToolTip(c, tech);
                _checkDetails.Add(detail);
                _checks.Controls.Add(icon, 0, row);
                _checks.Controls.Add(text, 1, row);
                if (r.ActionText is { } label && r.Action is { } action)
                {
                    var b = new Button { Text = label, AutoSize = true, MinimumSize = new Size(100, 32), Margin = new Padding(10, 6, 0, 0) };
                    b.Click += async (_, _) =>
                    {
                        b.Enabled = false;
                        try { await action(); } catch (Exception ex) { Log.Warn($"setup: {label}: {ex.Message}"); }
                        await RunChecks();
                    };
                    _checks.Controls.Add(b, 2, row);
                }
            }
        }
        _checks.ResumeLayout(true);
        Wrap();
    }

    // ---- 2: devices

    void AddRole(TableLayoutPanel grid, string title, ComboBox box, DeviceKind kind, string wakeHint, bool canSkip)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var icon = new Label
        {
            Font = new Font("Segoe UI Symbol", 13f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 6, 10, 0),
            MinimumSize = new Size(24, 0), TextAlign = ContentAlignment.TopCenter,
        };
        var text = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10),
        };
        var status = new Label { AutoSize = true, Margin = new Padding(0, 1, 0, 0) };
        text.Controls.Add(new Label { Text = title, Font = new Font(Font, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 8, 0, 0) });
        text.Controls.Add(status);
        _roleStatus.Add(status);
        grid.Controls.Add(icon, 0, row);
        grid.Controls.Add(text, 1, row);
        var role = new RoleRow { Box = box, Kind = kind, WakeHint = wakeHint, Icon = icon, Status = status };
        if (canSkip)
        {
            var b = new Button { AutoSize = true, MinimumSize = new Size(100, 32), Margin = new Padding(10, 8, 0, 0), Visible = false };
            b.Click += (_, _) => SkipOrUse(role);
            grid.Controls.Add(b, 2, row);
            role.Action = b;
        }
        _roles.Add(role);
    }

    /// <summary>"Don't use" a Click (nothing is saved for it), or "Use" it again (the strongest one found is taken).</summary>
    void SkipOrUse(RoleRow role)
    {
        bool skip = role.Action?.Text == "Don't use";
        role.Box.SelectedIndex = 0;
        if (role.Box == _click) _clickTouched = skip; else _leftTouched = skip;
        RefreshDevices();
    }

    /// <summary>Each device row in words: found (by name), chosen earlier, not used, or how to wake it.</summary>
    void UpdateRoles()
    {
        foreach (var r in _roles)
        {
            string? address = Address(r.Box);
            bool touched = r.Box == _click ? _clickTouched : r.Box == _leftClick ? _leftTouched : _trainerTouched;
            int found = _scan.OfKind(r.Kind).Count;
            string more = found > 1 ? $"  ({found} found: \"Show details\" to pick another)" : "";
            (string icon, Color color, string status, string? action) = address switch
            {
                null or "" when r.Action is not null && touched => ("–", SystemColors.GrayText, "Not used.", "Use"),
                null or "" => ("…", SystemColors.GrayText, r.WakeHint, null),
                _ when _scan.Devices.FirstOrDefault(d => d.AddressText == address) is { } seen =>
                    ("✔", Green, $"Found: {Friendly(seen)}{more}", "Don't use"),
                _ => ("✔", Green, "Chosen earlier. It is asleep or already connected, that's fine.", "Don't use"),
            };
            if (r.Icon.Text != icon) r.Icon.Text = icon;
            r.Icon.ForeColor = color;
            if (r.Status.Text != status) r.Status.Text = status;
            r.Status.ForeColor = color == Green ? SystemColors.ControlText : SystemColors.GrayText;
            if (r.Action is { } b)
            {
                b.Visible = action is not null;
                if (action is not null && b.Text != action) b.Text = action;
            }
        }
        Wrap();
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
        UpdateRoles();
    }

    /// <summary>Devices of the kind go into the box; the strongest is chosen while nothing was chosen by hand.</summary>
    void Offer(ComboBox box, DeviceKind kind, bool touched)
    {
        foreach (var d in _scan.OfKind(kind))
        {
            if (box.Items.Cast<Choice>().Any(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase))) continue;
            box.Items.Add(new Choice(d.AddressText, $"{Friendly(d)}  ({d.AddressText})"));
        }
        if (touched || _scan.Best(kind) is not { } best) return;
        bool nothing = box == _click || box == _leftClick ? box.SelectedIndex <= 0 : box.SelectedIndex < 0 && box.Text.Length == 0;
        if (!nothing) return;
        box.SelectedItem = box.Items.Cast<Choice>().First(c => c.Address.Equals(best.AddressText, StringComparison.OrdinalIgnoreCase));
    }

    void TakeFromList()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not SeenDevice d) return;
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

    static ComboBox Box() => new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };

    // ---- layout helpers

    /// <summary>A page: a column that grows with its content, in a panel that scrolls when the window is small.</summary>
    static (Panel Holder, TableLayoutPanel Page) Page()
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            Padding = new Padding(0, 0, 8, 0), GrowStyle = TableLayoutPanelGrowStyle.AddRows,
            ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) },
        };
        var holder = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
        holder.Controls.Add(page);
        return (holder, page);
    }

    static TableLayoutPanel Grid()
    {
        var g = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Margin = new Padding(0, 8, 0, 8) };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        return g;
    }

    static void AddRow(TableLayoutPanel grid, string label, Control control, string? note = null)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 16, 4) }, 0, row);
        if (note is null)
        {
            grid.Controls.Add(control, 1, row);
            grid.SetColumnSpan(control, 2);
            return;
        }
        var cell = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty };
        cell.Controls.Add(control);
        cell.Controls.Add(new Label { Text = note, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 8, 0, 0) });
        grid.Controls.Add(cell, 1, row);
        grid.SetColumnSpan(cell, 2);
    }

    static NumericUpDown Number(int min, int max, int decimals, double value) => new()
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = 1, Width = 90, Margin = new Padding(0, 4, 0, 4),
        Value = (decimal)Math.Clamp(value, min, max),
    };

    static CheckBox Check(string text, bool on) => new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };

    Label Bold(string text, int top = 0) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, top, 0, 6) };

    Label Wrapped(string text, bool gray = false, int top = 0)
    {
        // (wrapped at the designed width from the start: a label wider than the page leaves scroll bars behind)
        var l = new Label { Text = text, AutoSize = true, Margin = new Padding(0, top, 0, 4), MaximumSize = new Size(760, 0) };
        if (gray) l.ForeColor = SystemColors.GrayText;
        _wrapped.Add(l);
        return l;
    }

    /// <summary>Long labels wrap at the page's width (and the lines with an icon and a button at their middle column's).</summary>
    void Wrap()
    {
        var page = _pages[_page];
        int width = _holders[_page].ClientSize.Width - page.Padding.Horizontal - 4;
        if (width < 100) return;
        foreach (var l in _wrapped) l.MaximumSize = new Size(width, 0);
        _gears.WrapAt(width);
        int detail = Math.Max(150, width - 24 - 10 - 120 - 12);
        foreach (var l in _checkDetails.Concat(_roleStatus)) l.MaximumSize = new Size(detail, 0);
        page.PerformLayout();
    }

    // ---- preview (developer tool: setup-preview)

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
        _scan.Seen(0x112233445566, "[TV] Living room", DeviceKind.Other, -48, now);
        RefreshDevices();
    }

    /// <summary>Draws every page off screen (the setup-preview command), one bitmap per page; "details" also draws page 2 with them open.</summary>
    public List<Bitmap> RenderPages(bool withDetails = false)
    {
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-10000, -10000);
        ShowInTaskbar = false;
        Show();
        Application.DoEvents();
        var shots = new List<Bitmap>();
        for (int i = 0; i < _pages.Length + (withDetails ? 1 : 0); i++)
        {
            if (i == _pages.Length) { ShowPage(1); _details.Checked = true; }
            else ShowPage(i);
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
