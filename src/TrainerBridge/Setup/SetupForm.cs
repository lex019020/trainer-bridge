using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Setup;

/// <summary>
/// The setup wizard: what this computer needs, the trainer and the Click (a Bluetooth scan), the rider, and MyWhoosh
/// with how the bridge starts. Shown on the first start (no trainer set) and from the tray menu; it writes only the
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

    // 1: this computer
    readonly TableLayoutPanel _checks;
    readonly List<Label> _checkDetails = new();
    readonly Button _recheck;
    bool _checking;

    // 2: devices
    readonly DeviceScanner? _scanner;
    readonly DeviceScan _scan;
    readonly ListView _list;
    readonly Dictionary<ulong, ListViewItem> _rows = new();
    readonly ComboBox _trainer, _click, _leftClick;
    readonly CheckBox _showAll;
    readonly Label _scanState;
    readonly System.Windows.Forms.Timer _scanTimer = new() { Interval = 500 };
    bool _trainerTouched, _clickTouched, _leftTouched;

    // 3: rider
    readonly NumericUpDown _mass, _bike, _gear;
    readonly ComboBox _corner;
    readonly CheckBox _readRider, _autoConnect, _launchOffer;

    // 4: MyWhoosh and start
    readonly CheckBox _signIn, _desktop, _startMenu;

    static readonly (string Title, string Subtitle)[] Titles =
    [
        ("This computer", "What the bridge needs here. Red lines stop it from working; the others only matter in some setups."),
        ("Trainer and Click", "Wake them up: the bridge finds them over Bluetooth."),
        ("Rider", "For the road physics and the gear window."),
        ("MyWhoosh", "Once in MyWhoosh, and how Trainer Bridge starts."),
    ];

    static readonly (string Value, string Text)[] Corners =
        [("BottomLeft", "Bottom left"), ("BottomRight", "Bottom right"), ("TopLeft", "Top left"), ("TopRight", "Top right")];

    sealed record Choice(string Address, string Text)
    {
        public override string ToString() => Text;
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
        Font = new Font("Segoe UI", 9.75f);
        Text = "Trainer Bridge setup";
        Icon = SystemIcons.Application;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(820, 620);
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
        _cancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(96, 32), DialogResult = DialogResult.Cancel };
        _next = new Button { Text = "Next", AutoSize = true, MinimumSize = new Size(110, 32) };
        _back = new Button { Text = "Back", AutoSize = true, MinimumSize = new Size(96, 32) };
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
        p1.Controls.Add(Wrapped("Trainer Bridge is the trainer MyWhoosh sees on the network (Direct Connect): it drives your real " +
            "trainer over Bluetooth, gives it gears on the Zwift Click and passes ERG through."));
        _checks = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3, Margin = new Padding(0, 10, 0, 0) };
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _checks.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        p1.Controls.Add(_checks);
        _recheck = new Button { Text = "Check again", AutoSize = true, MinimumSize = new Size(110, 30), Margin = new Padding(0, 6, 0, 0) };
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
        p2.Controls.Add(Wrapped("Turn the pedals to wake the trainer and press a button on the Click. A device that is connected " +
            (running ? "(to this bridge, to MyWhoosh or to another app) does not show up; the bridge's own devices are listed as the current setting."
                     : "(to MyWhoosh, BikeControl or another app) does not show up: disconnect it there first.")));
        _list = new ListView
        {
            View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Top,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = new Padding(0, 8, 0, 4), Height = 190,
        };
        _list.Columns.Add("Device", 250);
        _list.Columns.Add("Name", 180);
        _list.Columns.Add("Address", 150);
        _list.Columns.Add("Signal", 80, HorizontalAlignment.Right);
        _list.DoubleClick += (_, _) => TakeFromList();
        p2.Controls.Add(_list);
        var scanRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty, WrapContents = false };
        _scanState = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 16, 0) };
        _showAll = new CheckBox { Text = "Show all devices", AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
        _showAll.CheckedChanged += (_, _) => { _list.Items.Clear(); _rows.Clear(); RefreshDevices(); };
        scanRow.Controls.AddRange([_scanState, _showAll]);
        p2.Controls.Add(scanRow);
        var pick = Grid();
        _trainer = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        _click = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        _leftClick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        AddRow(pick, "Trainer (FTMS)", _trainer);
        AddRow(pick, "Zwift Click v2, right", _click);
        AddRow(pick, "Zwift Click v2, left", _leftClick);
        p2.Controls.Add(pick);
        _trainer.TextUpdate += (_, _) => _trainerTouched = true;
        _trainer.SelectionChangeCommitted += (_, _) => _trainerTouched = true;
        _click.TextUpdate += (_, _) => _clickTouched = true;
        _click.SelectionChangeCommitted += (_, _) => _clickTouched = true;
        _leftClick.TextUpdate += (_, _) => _leftTouched = true;
        _leftClick.SelectionChangeCommitted += (_, _) => _leftTouched = true;
        if (cfg.TrainerAddress.Length > 0) Select(_trainer, new Choice(Norm(cfg.TrainerAddress), $"{Norm(cfg.TrainerAddress)}  (current setting)"));
        _click.Items.Add(new Choice("", "No Click (gears from the tray menu only)"));
        if (cfg.ClickAddress.Length > 0) Select(_click, new Choice(Norm(cfg.ClickAddress), $"{Norm(cfg.ClickAddress)}  (current setting)"));
        else _click.SelectedIndex = 0;
        _leftClick.Items.Add(new Choice("", "No left Click (optional)"));
        if (cfg.LeftClickAddress.Length > 0) Select(_leftClick, new Choice(Norm(cfg.LeftClickAddress), $"{Norm(cfg.LeftClickAddress)}  (current setting)"));
        else _leftClick.SelectedIndex = 0;
        p2.Controls.Add(Wrapped("Double-click a device in the list to choose it, or type an address. The left Click is optional: " +
            "its arrows move the frame in MyWhoosh menus and steer in a ride, \"−\" shifts down. Without the Zwift app it stops " +
            "after about 50 s, so the bridge restarts it every 40 s (a few seconds without presses each time).", gray: true));
        _scanTimer.Tick += (_, _) => RefreshDevices();

        // 3: rider
        var p3 = _pages[2];
        var rider = Grid();
        _mass = Number(30, 200, 1, cfg.RiderMassKg);
        _bike = Number(0, 40, 1, cfg.BikeMassKg);
        _gear = Number(1, cfg.GearRatios.Length, 0, cfg.StartGear);
        _corner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Margin = new Padding(0, 4, 0, 4) };
        foreach (var c in Corners) _corner.Items.Add(c.Text);
        _corner.SelectedIndex = Math.Max(0, Array.FindIndex(Corners, c => c.Value.Equals(cfg.OverlayCorner, StringComparison.OrdinalIgnoreCase)));
        AddRow(rider, "Rider and bike, kg", _mass, "until the bridge has read your weight in MyWhoosh");
        AddRow(rider, "Bike, kg", _bike, "added to the weight read in MyWhoosh");
        AddRow(rider, "Start gear", _gear, $"of {cfg.GearRatios.Length} (1 is the easiest)");
        AddRow(rider, "Gear window", _corner, "a small window with the gear and the mode, over MyWhoosh");
        p3.Controls.Add(rider);
        _readRider = Check("Read my name and weight in MyWhoosh (its home screen and pause menu)", cfg.ReadRider);
        _autoConnect = Check("Connect MyWhoosh's devices by itself on its device screen (otherwise: hold A there)", cfg.AutoConnect);
        _launchOffer = Check("While MyWhoosh is not running, a press on the Click offers to start it", cfg.LaunchOffer);
        p3.Controls.AddRange([_readRider, _autoConnect, _launchOffer]);

        // 4: MyWhoosh and start
        var p4 = _pages[3];
        p4.Controls.Add(Bold("In MyWhoosh, once"));
        p4.Controls.Add(Wrapped(
            "1.  Settings → Equipment: Virtual Shifting Off (the bridge has the gears), Direct Connect On, Auto Connect On.\n" +
            "2.  Reset H/W Save Data: MyWhoosh forgets the trainer itself (the trainer takes only one controller).\n" +
            "3.  On the device screen: Trainer, Power and Cadence → \"Trainer Bridge\" (the network icon). With \"Connect MyWhoosh's " +
            "devices by itself\" the bridge does it.\n" +
            "4.  The OpenBikeControl icon on that screen → Yes, so that the Click steers and works the menus (the bridge turns it on by itself).\n" +
            "5.  A heart rate strap or a power meter on the bike: directly in MyWhoosh, as before."));
        p4.Controls.Add(Bold("Trainer Bridge", top: 14));
        _signIn = Check("Start when I sign in to Windows", preview || Autostart.AtSignIn);
        _desktop = Check("Shortcut on the desktop", preview || Autostart.HasShortcut(Autostart.DesktopShortcut));
        _startMenu = Check("Shortcut in the Start menu", preview || Autostart.HasShortcut(Autostart.StartMenuShortcut));
        p4.Controls.AddRange([_signIn, _desktop, _startMenu]);
        p4.Controls.Add(Wrapped($"Settings are saved in {BridgeConfig.DefaultPath} (only what differs from the defaults; all keys are " +
            "in config.defaults.json next to it). This window is in the tray menu: Setup.", gray: true, top: 14));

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
            MessageBox.Show(this, "Choose the trainer: wake it up (turn the pedals) and wait until it shows in the list, or type its " +
                "Bluetooth address (like F8:E4:E9:01:02:03).", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_page == 1 && _leftClick.Text.Length > 0 && Address(_leftClick) is null && _leftClick.SelectedIndex != 0)
        {
            MessageBox.Show(this, "The left Click's address is not a Bluetooth address (like CC:0A:DF:01:02:03).", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_page == 1 && _click.Text.Length > 0 && Address(_click) is null && _click.SelectedIndex != 0)
        {
            MessageBox.Show(this, "The Click's address is not a Bluetooth address (like CC:0A:DF:01:02:03).", Text,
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
            ["StartGear"] = (int)_gear.Value,
            ["OverlayCorner"] = Corners[Math.Max(0, _corner.SelectedIndex)].Value,
            ["ReadRider"] = _readRider.Checked,
            ["AutoConnect"] = _autoConnect.Checked,
            ["LaunchOffer"] = _launchOffer.Checked,
        };
        try
        {
            if (SystemChecks.FindMyWhoosh() is { } aumid) values["MyWhooshLaunch"] = @"shell:AppsFolder\" + aumid;
        }
        catch (Exception ex) { Log.Warn($"setup: MyWhoosh not looked up: {ex.Message}"); }
        try
        {
            ConfigFile.Save(BridgeConfig.DefaultPath, values);
            Log.Info($"setup: saved {BridgeConfig.DefaultPath} (trainer {values["TrainerAddress"]}, click {values["ClickAddress"]})");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The settings could not be saved: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        var problems = new List<string>();
        Try("start at sign-in", () => { if (Autostart.AtSignIn != _signIn.Checked) Autostart.AtSignIn = _signIn.Checked; });
        Try("desktop shortcut", () => Autostart.SetShortcut(Autostart.DesktopShortcut, _desktop.Checked));
        Try("Start menu shortcut", () => Autostart.SetShortcut(Autostart.StartMenuShortcut, _startMenu.Checked));
        if (problems.Count > 0)
            MessageBox.Show(this, "Saved, but not done:\n" + string.Join("\n", problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        catch (Exception ex) { FillChecks([new CheckResult("Checks", CheckState.Unknown, ex.Message)]); }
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
            _checks.Controls.Add(new Label { Text = "Checking…", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 6, 0, 6) }, 1, 0);
            _checks.RowCount = 1;
        }
        else
        {
            var bold = new Font(Font, FontStyle.Bold);
            foreach (var r in results)
            {
                int row = _checks.RowCount++;
                _checks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var icon = new Label
                {
                    Text = r.State switch { CheckState.Ok => "✔", CheckState.Warn => "!", CheckState.Fail => "✖", _ => "?" },
                    ForeColor = r.State switch
                    {
                        CheckState.Ok => Color.FromArgb(46, 158, 79), CheckState.Warn => Color.FromArgb(201, 138, 0),
                        CheckState.Fail => Color.FromArgb(200, 55, 45), _ => SystemColors.GrayText,
                    },
                    Font = new Font("Segoe UI Symbol", 13f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 4, 10, 0),
                    MinimumSize = new Size(24, 0), TextAlign = ContentAlignment.TopCenter,
                };
                var text = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8),
                };
                var detail = new Label { Text = r.Detail, AutoSize = true, Margin = new Padding(0, 1, 0, 0) };
                text.Controls.Add(new Label { Text = r.Title, Font = bold, AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
                text.Controls.Add(detail);
                _checkDetails.Add(detail);
                _checks.Controls.Add(icon, 0, row);
                _checks.Controls.Add(text, 1, row);
                if (r.ActionText is { } label && r.Action is { } action)
                {
                    var b = new Button { Text = label, AutoSize = true, MinimumSize = new Size(0, 30), Margin = new Padding(10, 6, 0, 0) };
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
        int others = all.Count(d => d.Kind == DeviceKind.Other);
        _scanState.Text = _preview ? "" : $"Scanning… {all.Count - others} trainers and controllers, {others} other devices";

        Offer(_trainer, DeviceKind.Trainer, _trainerTouched);
        Offer(_click, DeviceKind.ClickRight, _clickTouched);
        Offer(_leftClick, DeviceKind.ClickLeft, _leftTouched);
    }

    /// <summary>Devices of the kind go into the box; the strongest is chosen while nothing was chosen by hand.</summary>
    void Offer(ComboBox box, DeviceKind kind, bool touched)
    {
        foreach (var d in _scan.OfKind(kind))
        {
            if (box.Items.Cast<Choice>().Any(c => c.Address.Equals(d.AddressText, StringComparison.OrdinalIgnoreCase))) continue;
            box.Items.Add(new Choice(d.AddressText, $"{(d.Name.Length > 0 ? d.Name : d.KindText)}  ({d.AddressText})"));
        }
        if (touched || _scan.Best(kind) is not { } best) return;
        bool nothing = box == _click || box == _leftClick ? box.SelectedIndex <= 0 : box.SelectedIndex < 0 && box.Text.Length == 0;
        if (!nothing) return;
        var choice = box.Items.Cast<Choice>().First(c => c.Address.Equals(best.AddressText, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = choice;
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
    }

    static string Norm(string address) => DeviceScan.Parse(address) is { } v ? DeviceScan.Format(v) : address.Trim();

    static void Select(ComboBox box, Choice choice)
    {
        if (!box.Items.Contains(choice)) box.Items.Add(choice);
        box.SelectedItem = choice;
    }

    /// <summary>The chosen device's address ("" for "no Click"), or what was typed if it is an address; null otherwise.</summary>
    static string? Address(ComboBox box)
    {
        if (box.SelectedItem is Choice c && c.Text == box.Text) return c.Address.Length == 0 ? "" : c.Address;
        return DeviceScan.Parse(box.Text) is { } v ? DeviceScan.Format(v) : null;
    }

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

    static CheckBox Check(string text, bool on) => new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

    Label Bold(string text, int top = 0) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, top, 0, 4) };

    Label Wrapped(string text, bool gray = false, int top = 0)
    {
        // (wrapped at the designed width from the start: a label wider than the page leaves scroll bars behind)
        var l = new Label { Text = text, AutoSize = true, Margin = new Padding(0, top, 0, 4), MaximumSize = new Size(760, 0) };
        if (gray) l.ForeColor = SystemColors.GrayText;
        _wrapped.Add(l);
        return l;
    }

    /// <summary>Long labels wrap at the page's width (and the checks' details at their column's).</summary>
    void Wrap()
    {
        var page = _pages[_page];
        int width = _holders[_page].ClientSize.Width - page.Padding.Horizontal - 4;
        if (width < 100) return;
        foreach (var l in _wrapped) l.MaximumSize = new Size(width, 0);
        int[] cols = _checks.GetColumnWidths();
        if (cols.Length == 3)
        {
            int detail = Math.Max(150, width - cols[0] - cols[2] - 12);
            foreach (var l in _checkDetails) l.MaximumSize = new Size(detail, 0);
        }
        page.PerformLayout();
    }

    // ---- preview (developer tool: setup-preview)

    void Seed()
    {
        FillChecks(
        [
            new("Bluetooth LE", CheckState.Ok, "The adapter supports Low Energy and is on."),
            new("Bonjour", CheckState.Fail, "Not installed: MyWhoosh finds the bridge on the network through Apple's Bonjour service " +
                "(Bonjour Print Services, or iTunes).", "Download Bonjour", () => Task.CompletedTask),
            new("BikeControl", CheckState.Ok, "Not running (it must not run together with the bridge)."),
            new("MyWhoosh", CheckState.Ok, "Installed (Microsoft Store app)."),
            new("Network", CheckState.Ok, "Private network."),
            new("Firewall", CheckState.Warn, "No rule for Trainer Bridge yet (only needed for MyWhoosh on another device; Windows may " +
                "also ask when the bridge starts).", "Allow (administrator)", () => Task.CompletedTask),
        ]);
        var now = DateTime.UtcNow;
        _scan.Seen(0xF8E4E9000001, "D500 V2 12345", DeviceKind.Trainer, -62, now);
        _scan.Seen(0xCC0ADF000001, "Zwift Click", DeviceKind.ClickRight, -55, now);
        _scan.Seen(0xCC0ADF000002, "Zwift Click", DeviceKind.ClickLeft, -58, now);
        _scan.Seen(0xD0A1B2000003, "Power meter 12345", DeviceKind.PowerMeter, -71, now);
        _scan.Seen(0x112233445566, "[TV] Living room", DeviceKind.Other, -48, now);
        RefreshDevices();
    }

    /// <summary>Draws every page off screen (the setup-preview command), one bitmap per page.</summary>
    public List<Bitmap> RenderPages()
    {
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-10000, -10000);
        ShowInTaskbar = false;
        Show();
        Application.DoEvents();
        var shots = new List<Bitmap>();
        for (int i = 0; i < _pages.Length; i++)
        {
            ShowPage(i);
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
