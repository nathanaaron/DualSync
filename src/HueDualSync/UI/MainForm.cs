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
    private readonly TrackBar _master = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, AutoSize = false };
    private readonly Label _masterValue = new() { AutoSize = true, Margin = new Padding(3, 14, 3, 0) };
    private readonly System.Windows.Forms.Timer _saveSoon = new() { Interval = 600 };
    private readonly ToggleSwitch _lights = new() { Margin = new Padding(3, 13, 3, 0) };
    private readonly ToolStripMenuItem _trayLights = new("Turn lights off");
    private readonly System.Windows.Forms.Timer _lightsPoll = new() { Interval = 20_000 };
    private bool _lightsBusy;
    private bool _launched;
    // brightness changes while not syncing go to the lights directly, coalesced (the Hue bridge allows ~1 group command/s)
    private readonly System.Windows.Forms.Timer _briSend = new() { Interval = 400 };
    private bool _briPending, _briSending;
    private readonly DisplayStateTracker _displayState = new();
    private IntPtr _displayNotify;
    // the TV's own power (Windows doesn't notice a TV switched off with its remote)
    private readonly System.Windows.Forms.Timer _tvPoll = new() { Interval = 3000 };
    private TvPowerTracker _tv = new();
    private bool _tvPolling, _tvUnreachableLogged;

    public MainForm(AppSettings settings, bool startHidden)
    {
        _settings = settings;
        _startHidden = startHidden || settings.StartMinimized;
        _engine = new SyncEngine(settings);

        Text = $"HueDualSync {Application.ProductVersion}";
        ClientSize = new Size(Theme.Em(this, 54), Theme.Em(this, 32));
        MinimumSize = new Size(Theme.Em(this, 48), Theme.Em(this, 28));
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Theme.AppIcon(new Size(Theme.Em(this, 2), Theme.Em(this, 2)));
        _tray.Icon = Theme.AppIcon(SystemInformation.SmallIconSize);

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

        _master.Value = Math.Clamp(_settings.MasterBrightness, 0, 100);
        _masterValue.Text = $"{_master.Value}%";
        _master.ValueChanged += (_, _) =>
        {
            _settings.MasterBrightness = _master.Value;   // read live by the senders
            _masterValue.Text = $"{_master.Value}%";
            _saveSoon.Stop(); _saveSoon.Start();
            QueueIdleBrightness();
        };
        _briSend.Tick += async (_, _) => await SendIdleBrightnessAsync();
        _saveSoon.Tick += (_, _) => { _saveSoon.Stop(); Save(); };
        _lights.Toggled += async on => await SetLightsAsync(on);
        _lightsPoll.Tick += async (_, _) => await RefreshLightsAsync();
        _lightsPoll.Start();
        Shown += async (_, _) => await RefreshLightsAsync();
        _tvPoll.Tick += async (_, _) => await PollTvAsync();
        ApplyTvOption();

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
        _master.Width = Theme.Em(this, 14);
        _master.Height = Theme.Em(this, 2.2);
        _master.Margin = new Padding(0, 8, 0, 0);
        var brightnessCaption = Caption("Brightness");
        brightnessCaption.Margin = new Padding(18, 14, 3, 0);
        _lights.Size = new Size(Theme.Em(this, 3.2), Theme.Em(this, 1.6));
        var lightsCaption = Caption("Lights");
        lightsCaption.Margin = new Padding(18, 14, 3, 0);
        new ToolTip().SetToolTip(_lights, "Turn the selected bridges' lights on or off (stops sync when turning off)");
        header.Controls.AddRange([_startStop, lightsCaption, _lights, brightnessCaption, _master, _masterValue, _summary]);
        new ToolTip().SetToolTip(_master, "Brightness for all bridges, on top of each bridge's own brightness");

        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        var optionsButton = Theme.Button("Options…");
        optionsButton.Margin = new Padding(12, 3, 3, 3);
        optionsButton.Click += (_, _) => ShowOptions();
        options.Controls.AddRange([Caption("Capture"), _display, Caption("Intensity"), _intensity, Caption("Theme"), _theme, optionsButton]);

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
        menu.Items.Add(_trayLights);
        _trayLights.Click += async (_, _) => await SetLightsAsync(!_lights.Checked);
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
        p.IsStreaming = () => _engine.SessionFor(b.Id)?.State == SessionState.Streaming;
        p.SettingsChanged += _ => Save();
        p.BrightnessChanged += _ => QueueIdleBrightness();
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
            p.CloseSettings();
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
                _lights.Checked = true;   // streaming switches the lights on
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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _displayNotify = DisplayPower.Register(Handle);
        // runs even when starting hidden in the tray (Load/Shown only fire once the window is shown)
        if (!_launched) { _launched = true; BeginInvoke(async () => await StartOnLaunchAsync()); }
        if (_displayNotify == IntPtr.Zero) Log.Write("Could not watch the display power state");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        DisplayPower.Unregister(_displayNotify);
        _displayNotify = IntPtr.Zero;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (DisplayPower.Parse(ref m) is { } state) OnDisplayState(state);
        base.WndProc(ref m);
    }

    private void OnDisplayState(DisplayState state)
    {
        bool first = _displayState.Current is null;
        var change = _displayState.Update(state);
        Log.Write(first ? $"Display is {state.ToString().ToLowerInvariant()}" : $"Display turned {state.ToString().ToLowerInvariant()}");
        var tv = _settings.FollowTv ? _tv.Current : null;
        if (change == DisplayChange.TurnedOn && !DisplaySources.Accept(DisplaySource.Windows, change, tv))
        {
            Log.Write("Ignoring it: the TV is off");
            return;
        }
        HandleDisplayChange(change, "display", () => _displayState.Current != DisplayState.Off);
    }

    /// <summary>Starts or stops TV polling to match the options.</summary>
    private void ApplyTvOption()
    {
        _tv = new TvPowerTracker();   // a new TV (or turning it back on) starts from "unknown", like app start
        _tvUnreachableLogged = false;
        bool on = _settings.FollowTv && _settings.TvIp.Length > 0;
        _tvPoll.Enabled = on;
        if (on) _ = PollTvAsync();
    }

    private async Task PollTvAsync()
    {
        if (_tvPolling || !_settings.FollowTv || _settings.TvIp.Length == 0) return;
        _tvPolling = true;
        var tracker = _tv;
        string name = _settings.TvName.Length > 0 ? _settings.TvName : "TV";
        try
        {
            if (_settings.TvKind == TvKind.Unknown)
            {
                // chosen by address only (e.g. from the command line): find out what it is once
                var found = await TvPower.IdentifyAsync(_settings.TvIp);
                if (tracker != _tv || found is null) return;
                (_settings.TvKind, _settings.TvName) = (found.Kind, _settings.TvName.Length > 0 ? _settings.TvName : found.Name);
                Log.Write($"TV at {_settings.TvIp}: {found}");
                Save();
            }
            var polled = await TvPower.GetPowerAsync(_settings.TvKind, _settings.TvIp);
            if (tracker != _tv) return;   // the TV option changed meanwhile
            bool first = tracker.Current is null && polled is not null;
            var change = tracker.Update(polled);
            if (polled is null && tracker.Unreachable && !_tvUnreachableLogged)
            {
                _tvUnreachableLogged = true;
                Log.Write($"{name} is not answering at {_settings.TvIp}{(change == DisplayChange.TurnedOff ? ", treating it as off" : "")}");
            }
            if (polled is not null && _tvUnreachableLogged) { _tvUnreachableLogged = false; Log.Write($"{name} is answering again"); }
            if (first) Log.Write($"{name} is {(polled == DisplayState.On ? "on" : "in standby")}");
            else if (polled is not null && change != DisplayChange.None) Log.Write($"{name} turned {(change == DisplayChange.TurnedOn ? "on" : "off")}");
            if (change != DisplayChange.None)
                HandleDisplayChange(change, "TV", () => _settings.FollowTv && tracker == _tv && tracker.Current != DisplayState.Off);
        }
        finally { _tvPolling = false; }
    }

    /// <summary>Does what the Options ask for when the display (Windows' or the TV) turns on or off.</summary>
    private async void HandleDisplayChange(DisplayChange change, string what, Func<bool> stillOn)
    {
        var plan = DisplayPlan.For(change, _settings, _engine.IsRunning);
        if (plan == default) return;
        try
        {
            if (change == DisplayChange.TurnedOn)
            {
                await Task.Delay(2000);   // after waking from sleep, give the network a moment
                if (!stillOn()) return;
            }
            if (plan.StopSync && _engine.IsRunning)
            {
                Log.Write($"Stopping sync ({what} turned off)");
                await _engine.StopAsync();
            }
            if (plan.StartSync && !_engine.IsRunning && _settings.Bridges.Any(b => b.Enabled && b.IsPaired))
            {
                Log.Write($"Starting sync ({what} turned on)");
                await _engine.StartAsync();
                _lights.Checked = true;
            }
            if (plan.Lights is { } on)
            {
                Log.Write($"Turning the lights {(on ? "on" : "off")} ({what} turned {(on ? "on" : "off")})");
                await SetLightsAsync(on);
            }
        }
        catch (Exception ex) { Log.Write($"Sync error: {ex.Message}"); }
        finally { RefreshStatus(); }
    }

    /// <summary>The Lights switch: on/off without syncing. Turning off stops sync first (the stream would override it).</summary>
    private async Task SetLightsAsync(bool on)
    {
        if (_lightsBusy) return;
        if (on && _engine.IsRunning) { _lights.Checked = true; return; }   // syncing: already on
        _lightsBusy = true;
        _lights.Enabled = _trayLights.Enabled = false;
        _lights.Checked = on;
        try
        {
            if (!on && _engine.IsRunning) await _engine.StopAsync();
            if (!await LightPower.SetAsync(_settings.Bridges, on, _settings.MasterBrightness))
                _lights.Checked = await LightPower.AnyOnAsync(_settings.Bridges) ?? !on;
        }
        finally
        {
            _lightsBusy = false;
            _lights.Enabled = _trayLights.Enabled = true;
            _trayLights.Text = _lights.Checked ? "Turn lights off" : "Turn lights on";
            RefreshStatus();
        }
    }

    /// <summary>A brightness slider moved: while not syncing, dim the lights themselves (if they are on).</summary>
    private void QueueIdleBrightness()
    {
        if (_engine.IsRunning || !_lights.Checked) return;   // syncing: the sender applies it to the stream
        _briPending = true;
        if (!_briSend.Enabled) _briSend.Start();
    }

    private async Task SendIdleBrightnessAsync()
    {
        if (_briSending) return;
        if (!_briPending || _engine.IsRunning || _lightsBusy) { _briPending = false; _briSend.Stop(); return; }
        _briPending = false;
        _briSending = true;
        try { await LightPower.SetBrightnessAsync(_settings.Bridges, _settings.MasterBrightness); }
        finally
        {
            _briSending = false;
            if (!_briPending) _briSend.Stop();   // otherwise the next tick sends the newest value
        }
    }

    /// <summary>Show whether the lights are on (they can also be switched by other apps).</summary>
    private async Task RefreshLightsAsync()
    {
        if (_lightsBusy || _engine.IsRunning) return;
        if (await LightPower.AnyOnAsync(_settings.Bridges) is { } on && !_lightsBusy && !_engine.IsRunning)
        {
            _lights.Checked = on;
            _trayLights.Text = on ? "Turn lights off" : "Turn lights on";
        }
    }

    private async Task StartOnLaunchAsync()
    {
        if (!_settings.StartSyncOnLaunch || _engine.IsRunning || !_settings.Bridges.Any(b => b.Enabled && b.IsPaired)) return;
        Log.Write("Starting sync (start sync when HueDualSync starts)");
        try
        {
            await _engine.StartAsync();   // bridges not reachable yet (e.g. right after boot) keep retrying
            _lights.Checked = true;
        }
        catch (Exception ex) { Log.Write($"Sync error: {ex.Message}"); }
        RefreshStatus();
    }

    private void ShowOptions()
    {
        using var dlg = new OptionsDialog(_settings);
        var tvBefore = (_settings.FollowTv, _settings.TvIp, _settings.TvKind);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Save();
        if ((_settings.FollowTv, _settings.TvIp, _settings.TvKind) != tvBefore) ApplyTvOption();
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
        _tvPoll.Stop();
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

}
