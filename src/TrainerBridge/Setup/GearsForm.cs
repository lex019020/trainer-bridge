using TrainerBridge.Core;
using TrainerBridge.Core.Setup;

namespace TrainerBridge.Setup;

/// <summary>
/// The tray's "Gears…": the gear choices on their own. Save writes them to config.json and the running bridge takes
/// them at once (the gear becomes the one nearest the ratio ridden now).
/// </summary>
sealed class GearsForm : Form
{
    readonly GearsPanel _panel;

    public GearsForm(BridgeConfig cfg)
    {
        Text = "Trainer Bridge — Gears";
        Font = new Font("Segoe UI", 10f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 720);
        MinimumSize = new Size(640, 480);
        Icon = SystemIcons.Application;

        var title = new Label
        {
            Text = "Gears", AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0, 0, 0, 2),
        };
        var subtitle = new Label
        {
            Text = "Which gears \"+\" and \"−\" go through. The numbers are worked out for your weight " +
                   $"({cfg.MassKg:0.#} kg with the bike) on a road with no wind.",
            AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(760, 0), Margin = new Padding(0, 0, 0, 8),
        };
        _panel = new GearsPanel(cfg, cfg.MassKg);
        var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 0, 8, 0) };
        page.Controls.Add(title);
        page.Controls.Add(subtitle);
        page.Controls.Add(_panel);
        var holder = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24, 16, 16, 8) };
        holder.Controls.Add(page);

        var save = new Button { Text = "Save", AutoSize = true, Padding = new Padding(12, 2, 12, 2), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, Padding = new Padding(12, 2, 12, 2), DialogResult = DialogResult.Cancel };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(16, 8, 16, 12) };
        footer.Controls.AddRange([save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;

        Controls.Add(holder);
        Controls.Add(footer);
        void Wrap()
        {
            int w = holder.ClientSize.Width - holder.Padding.Horizontal - 12;
            subtitle.MaximumSize = new Size(Math.Max(200, w), 0);
            _panel.WrapAt(w);
        }
        Resize += (_, _) => Wrap();
        Shown += (_, _) => Wrap();
    }

    /// <summary>Shows the window; on Save writes config.json and applies the gears to <paramref name="cfg"/> (true then).</summary>
    public static bool Run(BridgeConfig cfg, IWin32Window? owner = null)
    {
        using var form = new GearsForm(cfg);
        if (form.ShowDialog(owner) != DialogResult.OK) return false;
        var values = form._panel.Values();
        try { ConfigFile.Save(BridgeConfig.DefaultPath, values); }
        catch (Exception ex)
        {
            MessageBox.Show($"The gears could not be saved: {ex.Message}", form.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        form._panel.ApplyTo(cfg);
        Log.Info($"gears: saved {string.Join(", ", values.Select(kv => $"{kv.Key} {kv.Value}"))}");
        return true;
    }

    /// <summary>Draws the window off screen (the gears-preview command).</summary>
    public Bitmap Render()
    {
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-10000, -10000);
        ShowInTaskbar = false;
        Show();
        Application.DoEvents();
        PerformLayout();
        OnResize(EventArgs.Empty);
        Application.DoEvents();
        var bmp = new Bitmap(Width, Height);
        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        Close();
        return bmp;
    }
}
