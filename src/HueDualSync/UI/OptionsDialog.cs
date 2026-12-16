using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>App-wide options (separate from each bridge's settings). Changes apply on OK.</summary>
public sealed class OptionsDialog : Form
{
    public OptionsDialog(AppSettings s)
    {
        Text = "Options";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Icon = Theme.AppIcon(new Size(Theme.Em(this, 2), Theme.Em(this, 2)));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var autostart = Check("Start HueDualSync when Windows starts (in the tray)", Autostart.IsEnabled);
        autostart.Margin = new Padding(3, 4, 3, 2);
        var syncOnLaunch = Check("Start sync when HueDualSync starts", s.StartSyncOnLaunch);
        syncOnLaunch.Margin = new Padding(3, 2, 3, 2);
        var lightsOn = Check("Turn the lights on", s.LightsOnWhenDisplayOn);
        var syncOn = Check("Start sync", s.StartWhenDisplayOn);
        var lightsOff = Check("Turn the lights off (stops sync first)", s.LightsOffWhenDisplayOff);
        var syncOff = Check("Stop sync", s.StopWhenDisplayOff);

        // TV: Windows can't tell when a TV is switched off with its own remote, so ask the TV
        var followTv = Check("Also follow the TV's own power", s.FollowTv);
        followTv.Margin = new Padding(3, 4, 3, 2);
        _tvIp.Width = Theme.Em(this, 9);
        _tvIp.Text = s.TvIp;
        _tvName = s.TvName;
        _tvKind.Items.AddRange(Enum.GetValues<TvKind>().Select(k => new KindChoice(k)).ToArray());
        SetKind(s.TvKind);
        Theme.FitCombo(_tvKind);
        var find = Theme.Button("Find TV");
        find.Margin = new Padding(6, 1, 3, 3);
        var check = Theme.Button("Check");
        check.Margin = new Padding(3, 1, 3, 3);
        find.Click += async (_, _) => await FindTvAsync(find);
        check.Click += async (_, _) => await CheckTvAsync(check);
        // a typed address is a different TV: find out what it is again
        _tvIp.TextChanged += (_, _) => { if (!_settingIp) { _tvName = ""; SetKind(TvKind.Unknown); } };
        var tvRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(13, 2, 3, 0) };
        tvRow.Controls.AddRange([new Label { Text = "TV address", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, _tvIp, find, check]);
        var kindRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(13, 0, 3, 0) };
        kindRow.Controls.AddRange([new Label { Text = "Ask it as", AutoSize = true, Margin = new Padding(3, 6, 3, 0) }, _tvKind]);
        new ToolTip().SetToolTip(_tvKind, "Found automatically by Find TV / Check. \"Network presence\" works for any TV that drops off the network in standby.");
        void EnableTv() => tvRow.Enabled = kindRow.Enabled = followTv.Checked;
        followTv.CheckedChanged += (_, _) => EnableTv();
        EnableTv();

        var ok = Theme.Button("OK");
        var cancel = Theme.Button("Cancel");
        ok.Click += (_, _) =>
        {
            string ip = _tvIp.Text.Trim();
            if (followTv.Checked && ip.Length == 0)
            {
                MessageBox.Show(this, "Enter the TV's address, or use Find TV.", "Options", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            (s.FollowTv, s.TvIp, s.TvName, s.TvKind) = (followTv.Checked, ip, _tvName, Kind);
            (s.LightsOnWhenDisplayOn, s.StartWhenDisplayOn, s.LightsOffWhenDisplayOff, s.StopWhenDisplayOff) =
                (lightsOn.Checked, syncOn.Checked, lightsOff.Checked, syncOff.Checked);
            s.StartSyncOnLaunch = syncOnLaunch.Checked;
            try
            {
                // also refresh it if the app has moved since it was turned on
                if (autostart.Checked != Autostart.IsEnabled || (autostart.Checked && !Autostart.IsCurrent)) Autostart.Set(autostart.Checked);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not change starting with Windows: {ex.Message}", "Options", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
        };
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([ok, cancel]);

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.Add(Heading("Startup"));
        stack.Controls.AddRange([autostart, syncOnLaunch]);
        var display = Heading("Display");
        display.Margin = new Padding(3, 16, 3, 4);
        stack.Controls.Add(display);
        stack.Controls.Add(Help("Follows Windows turning the screen on and off (e.g. display sleep). Applies to the selected " +
                                "bridges' entertainment areas. Opening HueDualSync with the screen already on doesn't count."));
        stack.Controls.Add(SubHeading("When the display turns on"));
        stack.Controls.AddRange([lightsOn, syncOn]);
        stack.Controls.Add(SubHeading("When the display turns off"));
        stack.Controls.AddRange([lightsOff, syncOff]);
        var tvHeading = SubHeading("TV");
        tvHeading.Margin = new Padding(3, 14, 3, 2);
        stack.Controls.Add(tvHeading);
        var tvHelp = Help("Windows can't tell when a TV is switched off with its own remote (the HDMI link stays up). " +
                          "With this on, the TV going to standby or coming on counts as the display turning off or on. " +
                          "Sony, Samsung, Roku TVs (TCL, Hisense, Sharp…) and Philips report their power directly; any " +
                          "other TV works if it drops off the network in standby. No key or pairing is needed.");
        tvHelp.Margin = new Padding(3, 0, 3, 4);
        stack.Controls.Add(tvHelp);
        stack.Controls.AddRange([followTv, tvRow, kindRow]);
        _tvStatus.Margin = new Padding(16, 2, 3, 0);
        _tvStatus.MaximumSize = new Size(Theme.Em(this, 26), 0);
        stack.Controls.Add(_tvStatus);
        stack.Controls.Add(buttons);
        Controls.Add(stack);
    }

    private readonly TextBox _tvIp = new() { Margin = new Padding(3, 3, 3, 3) };
    private readonly ComboBox _tvKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(3, 3, 3, 3) };
    private readonly Label _tvStatus = new() { AutoSize = true, ForeColor = Theme.Muted };
    private string _tvName = "";
    private bool _settingIp;

    private sealed record KindChoice(TvKind Kind)
    {
        public override string ToString() => Kind == TvKind.Unknown ? "Automatic" : TvPower.Describe(Kind) is var d && d.Length > 0 ? char.ToUpper(d[0]) + d[1..] : "";
    }

    private TvKind Kind => (_tvKind.SelectedItem as KindChoice)?.Kind ?? TvKind.Unknown;
    private void SetKind(TvKind k) => _tvKind.SelectedItem = _tvKind.Items.Cast<KindChoice>().FirstOrDefault(c => c.Kind == k);

    private void Choose(TvInfo tv)
    {
        _settingIp = true;
        _tvIp.Text = tv.Ip;
        _settingIp = false;
        _tvName = tv.Name;
        SetKind(tv.Kind);
    }

    private async Task FindTvAsync(Button find)
    {
        find.Enabled = false;
        _tvStatus.Text = "Looking for TVs on the network…";
        try
        {
            var tvs = await TvPower.DiscoverAsync(TimeSpan.FromSeconds(3));
            if (IsDisposed) return;
            if (tvs.Count == 0)
            {
                _tvStatus.Text = "No TV answered. Is it on and on the same network? You can also type its address and press Check.";
                return;
            }
            if (tvs.Count == 1) { await ShowFoundAsync(tvs[0]); return; }
            // several: let the user pick
            _tvStatus.Text = $"Found {tvs.Count} TVs, choose one.";
            var menu = new ContextMenuStrip();
            foreach (var tv in tvs) menu.Items.Add(tv.ToString(), null, async (_, _) => await ShowFoundAsync(tv));
            menu.Show(find, new Point(0, find.Height));
        }
        catch (Exception ex) { if (!IsDisposed) _tvStatus.Text = $"Search failed: {ex.Message}"; }
        finally { if (!IsDisposed) find.Enabled = true; }
    }

    private async Task ShowFoundAsync(TvInfo tv)
    {
        Choose(tv);
        var power = await TvPower.GetPowerAsync(tv.Kind, tv.Ip);
        if (!IsDisposed) _tvStatus.Text = $"{tv}: {Describe(power, tv.Kind)}";
    }

    private async Task CheckTvAsync(Button check)
    {
        string ip = _tvIp.Text.Trim();
        if (ip.Length == 0) { _tvStatus.Text = "Enter the TV's address, or use Find TV."; return; }
        check.Enabled = false;
        try
        {
            var kind = Kind;
            if (kind == TvKind.Unknown)
            {
                _tvStatus.Text = "Finding out what this is…";
                var tv = await TvPower.IdentifyAsync(ip);
                if (IsDisposed) return;
                if (tv is null) { _tvStatus.Text = $"Nothing answered at {ip}. Is the TV on?"; return; }
                if (_tvName.Length == 0) _tvName = tv.Name;
                SetKind(kind = tv.Kind);
            }
            _tvStatus.Text = "Asking the TV…";
            var power = await TvPower.GetPowerAsync(kind, ip);
            if (IsDisposed) return;
            _tvStatus.Text = $"{(_tvName.Length > 0 ? _tvName : ip)} ({TvPower.Describe(kind)}): {Describe(power, kind)}";
        }
        finally { if (!IsDisposed) check.Enabled = true; }
    }

    private static string Describe(DisplayState? power, TvKind kind) => power switch
    {
        DisplayState.On when kind == TvKind.Network => "answering (counts as on; turn it off to check it stops answering)",
        DisplayState.On => "on",
        DisplayState.Off => "in standby",
        _ => "not answering"
    };

    private static CheckBox Check(string text, bool on) =>
        new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(16, 4, 3, 2) };

    private Label Heading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold), Margin = new Padding(3, 0, 3, 4) };

    private Label SubHeading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 2) };

    private Label Help(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(Theme.Em(this, 26), 0), ForeColor = Theme.Muted };
}
