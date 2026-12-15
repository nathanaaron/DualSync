using System.Drawing.Drawing2D;
using HueDualSync.Core;

namespace HueDualSync.UI;

public sealed class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly SyncEngine _engine;
    private readonly bool _startHidden;
    private bool _exiting;

    private readonly Button _startStop = Theme.Button("Start sync", primary: true);
    private readonly Label _summary = new() { AutoSize = true, Margin = new Padding(12, 16, 3, 0), ForeColor = Theme.Muted };
    private readonly ComboBox _display = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340, Margin = new Padding(3, 6, 3, 3) };
    private readonly ComboBox _intensity = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Margin = new Padding(3, 6, 3, 3) };
    private readonly ComboBox _theme = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, Margin = new Padding(3, 6, 3, 3) };
    private readonly FlowLayoutPanel _bridges = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 8.5f) };
    private readonly NotifyIcon _tray = new() { Text = "HueDualSync" };
    private readonly ToolStripMenuItem _trayStartStop = new("Start sync");
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 1000 };

    public MainForm(AppSettings settings, bool startHidden)
    {
        _settings = settings;
        _startHidden = startHidden || settings.StartMinimized;
        _engine = new SyncEngine(settings);

        Text = $"HueDualSync {Application.ProductVersion}";
        ClientSize = new Size(Theme.Em(this, 54), Theme.Em(this, 32));
        MinimumSize = new Size(Theme.Em(this, 48), Theme.Em(this, 28));
        StartPosition = FormStartPosition.CenterScreen;
        Icon = _tray.Icon = MakeIcon();

        BuildLayout();
        BuildTray();
        PopulateDisplays();

        _intensity.Items.AddRange(Enum.GetNames<Intensity>());
        _intensity.SelectedItem = _settings.Intensity.ToString();
        _intensity.SelectedIndexChanged += (_, _) => { _settings.Intensity = Enum.Parse<Intensity>((string)_intensity.SelectedItem!); Save(); };
        _theme.Items.AddRange(Enum.GetNames<AppTheme>());
        _theme.SelectedItem = _settings.Theme.ToString();
        _theme.SelectedIndexChanged += async (_, _) =>
        {
            var t = Enum.Parse<AppTheme>((string)_theme.SelectedItem!);
            if (t == _settings.Theme) return;
            _settings.Theme = t;
            Save();
            if (MessageBox.Show(this, "The theme applies after HueDualSync restarts. Restart now?", "Theme",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await RestartAsync();
        };
        _display.SelectedIndexChanged += async (_, _) =>
        {
            if (_display.SelectedItem is not DisplayChoice d || d.DeviceName == _settings.DisplayDeviceName) return;
            _settings.DisplayDeviceName = d.DeviceName;
            Save();
            if (_engine.IsRunning) { await _engine.StopAsync(); await _engine.StartAsync(); }
        };

        Theme.FitCombo(_display, 12);
        Theme.FitCombo(_intensity);
        Theme.FitCombo(_theme);

        foreach (var b in _settings.Bridges) AddBridgePanel(b);
        _startStop.Click += async (_, _) => await ToggleSyncAsync();
        _engine.SessionChanged += s => BeginInvokeSafe(() => RefreshStatus());
        Log.Line += line => BeginInvokeSafe(() => AppendLog(line));
        _uiTimer.Tick += (_, _) => RefreshStatus();
        _uiTimer.Start();
        RefreshStatus();
    }

    private void BuildLayout()
    {
        var header = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        header.Controls.AddRange([_startStop, _summary]);

        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        options.Controls.AddRange([Caption("Capture"), _display, Caption("Intensity"), _intensity, Caption("Theme"), _theme]);

        var addBridge = Theme.Button("Add bridge…");
        addBridge.Click += (_, _) => AddBridge();
        var bridgesHeader = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        bridgesHeader.Controls.AddRange([new Label { Text = "Bridges", AutoSize = true, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), Margin = new Padding(3, 11, 10, 0) }, addBridge]);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(10) };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        grid.Controls.Add(header, 0, 0);
        grid.Controls.Add(options, 0, 1);
        grid.Controls.Add(bridgesHeader, 0, 2);
        grid.Controls.Add(_bridges, 0, 3);
        grid.Controls.Add(_log, 0, 4);
        Controls.Add(grid);
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        menu.Items.Add(_trayStartStop);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, async (_, _) => await ExitAsync());
        _trayStartStop.Click += async (_, _) => await ToggleSyncAsync();
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.Visible = true;
    }

    private void PopulateDisplays()
    {
        try
        {
            var displays = _engine.GetDisplays();
            _display.Items.AddRange(displays.ToArray<object>());
            _display.SelectedItem = displays.FirstOrDefault(d => d.DeviceName == _settings.DisplayDeviceName) ?? displays.FirstOrDefault();
            if (_display.SelectedItem is DisplayChoice d && _settings.DisplayDeviceName != d.DeviceName)
            {
                _settings.DisplayDeviceName = d.DeviceName;
                Save();
            }
        }
        catch (Exception ex)
        {
            _display.Items.Add("(screen capture unavailable)");
            Log.Write($"Could not list displays: {ex.Message}");
        }
    }

    private void AddBridgePanel(BridgeSettings b)
    {
        var p = new BridgePanel(b) { Margin = new Padding(3, 3, 3, 6) };
        p.SettingsChanged += _ => Save();
        p.BridgeEnabledChanged += async x =>
        {
            Save();
            if (!_engine.IsRunning) { RefreshStatus(); return; }
            if (x.Enabled) await _engine.StartBridgeAsync(x); else await _engine.StopBridgeAsync(x);
            RefreshStatus();
        };
        p.AreaChanged += async x =>
        {
            Save();
            if (_engine.IsRunning && x.Enabled) await _engine.StartBridgeAsync(x);
        };
        p.RemoveRequested += async x =>
        {
            if (MessageBox.Show(this, $"Remove '{x.Name}' ({x.Ip})? You can pair it again later.", "Remove bridge",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await _engine.StopBridgeAsync(x);
            _settings.Bridges.Remove(x);
            Save();
            _bridges.Controls.Remove(p);
            p.Dispose();
        };
        _bridges.Controls.Add(p);
    }

    private void AddBridge()
    {
        using var dlg = new PairDialog();
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result is null) return;
        var b = dlg.Result;
        var existing = _settings.Bridges.FirstOrDefault(x => x.Ip == b.Ip || (x.BridgeId != "" && x.BridgeId == b.BridgeId));
        if (existing != null)
        {
            var panel = _bridges.Controls.OfType<BridgePanel>().FirstOrDefault(p => p.Bridge == existing);
            if (panel != null) { _bridges.Controls.Remove(panel); panel.Dispose(); }
            _settings.Bridges.Remove(existing);
        }
        _settings.Bridges.Add(b);
        Save();
        AddBridgePanel(b);
    }

    private async Task ToggleSyncAsync()
    {
        _startStop.Enabled = _trayStartStop.Enabled = false;
        try
        {
            if (_engine.IsRunning) await _engine.StopAsync();
            else
            {
                if (!_settings.Bridges.Any(b => b.Enabled && b.IsPaired))
                {
                    MessageBox.Show(this, "Select at least one bridge to sync to.", "HueDualSync");
                    return;
                }
                await _engine.StartAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Sync error: {ex.Message}");
            MessageBox.Show(this, ex.Message, "HueDualSync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _startStop.Enabled = _trayStartStop.Enabled = true;
            RefreshStatus();
        }
    }

    private void RefreshStatus()
    {
        bool running = _engine.IsRunning;
        _startStop.Text = _trayStartStop.Text = running ? "Stop sync" : "Start sync";
        _display.Enabled = true;
        int streaming = 0;
        foreach (var p in _bridges.Controls.OfType<BridgePanel>())
        {
            var s = _engine.SessionFor(p.Bridge.Id);
            if (s?.State == SessionState.Streaming) streaming++;
            p.ShowSession(s, running);
        }
        _summary.Text = running
            ? $"Syncing to {streaming} bridge(s) · capturing {_engine.CaptureFps:0} fps"
            : $"{_settings.Bridges.Count(b => b.Enabled)} of {_settings.Bridges.Count} bridge(s) selected";
        var tip = running ? $"HueDualSync – syncing ({streaming})" : "HueDualSync – idle";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    private void AppendLog(string line)
    {
        if (_log.TextLength > 60_000) _log.Text = _log.Text[^30_000..];
        _log.AppendText(line + Environment.NewLine);
    }

    private void Save()
    {
        try { _settings.Save(); }
        catch (Exception ex) { Log.Write($"Could not save settings: {ex.Message}"); }
    }

    protected override void SetVisibleCore(bool value)
    {
        // start in the tray when asked to, without flashing the window
        if (_startHidden && !IsHandleCreated) { CreateHandle(); value = false; }
        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;   // closing the window keeps syncing in the tray
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    private async Task ExitAsync()
    {
        _exiting = true;
        _uiTimer.Stop();
        await _engine.StopAsync();
        _engine.Dispose();
        _tray.Visible = false;
        Application.Exit();
    }

    private async Task RestartAsync()
    {
        System.Diagnostics.Process.Start(Environment.ProcessPath!, "--restarted");
        await ExitAsync();
    }

    private void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(a);
    }

    private static Label Caption(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(10, 10, 3, 0) };

    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var left = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), Color.FromArgb(255, 140, 0), Color.FromArgb(220, 40, 160), 45f);
            g.FillEllipse(left, 2, 6, 18, 20);
            using var right = new LinearGradientBrush(new Rectangle(2, 2, 28, 28), Color.FromArgb(0, 170, 255), Color.FromArgb(120, 60, 255), 45f);
            g.FillEllipse(right, 12, 6, 18, 20);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
