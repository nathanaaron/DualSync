using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>Settings and live status for one bridge.</summary>
public sealed class BridgePanel : UserControl
{
    private readonly BridgeSettings _b;
    private readonly CheckBox _enabled = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Label _sub = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 6, 3, 0) };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
    private readonly ComboBox _area = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(3, 8, 3, 3) };
    private readonly TrackBar _bri = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 150, AutoSize = false, Height = 30, Margin = new Padding(3, 6, 3, 3) };
    private readonly Label _briValue = new() { AutoSize = true, Margin = new Padding(0, 11, 6, 0), Width = 40 };
    private readonly NumericUpDown _delay = new() { Minimum = 0, Maximum = 2000, Increment = 10, Width = 75, Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _refresh = Theme.Button("↻");
    private readonly Button _settings = Theme.Button("Settings…");
    private readonly Button _remove = Theme.Button("Remove");
    private bool _loading;

    public event Action<BridgeSettings>? BridgeEnabledChanged;
    public event Action<BridgeSettings>? AreaChanged;
    public event Action<BridgeSettings>? SettingsChanged;
    public event Action<BridgeSettings>? BrightnessChanged;
    public event Action<BridgeSettings>? RemoveRequested;

    public BridgeSettings Bridge => _b;

    /// <summary>Whether this bridge is currently streaming (set by the main window).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<bool> IsStreaming { get; set; } = () => false;

    public BridgePanel(BridgeSettings b)
    {
        _b = b;
        BorderStyle = BorderStyle.FixedSingle;
        Padding = new Padding(10, 8, 10, 8);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _bri.Width = Theme.Em(this, 10);
        _bri.Height = Theme.Em(this, 2);
        _delay.Width = TextRenderer.MeasureText("20000", _delay.Font).Width + SystemInformation.VerticalScrollBarWidth;
        _area.Width = Theme.Em(this, 12);

        _enabled.Text = b.Name;
        _enabled.Checked = b.Enabled;
        _sub.Text = $"{(b.Kind == BridgeKind.DiyHue ? "diyHue" : "Hue Bridge")} · {b.Ip}";
        _bri.Value = Math.Clamp(b.Brightness, 0, 100);
        _briValue.Text = $"{_bri.Value}%";
        _delay.Value = Math.Clamp(b.DelayMs, 0, 2000);
        SetStatus("Idle", Theme.Muted);

        var top = Row();
        top.Controls.AddRange([_enabled, _sub, _status]);

        var bottom = Row();
        bottom.Controls.AddRange([
            Caption("Area"), _area, _refresh,
            Caption("Brightness"), _bri, _briValue,
            Caption("Delay ms"), _delay, _settings, _remove]);

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.AddRange([top, bottom]);
        Controls.Add(stack);

        new ToolTip().SetToolTip(_enabled, "Include this bridge when syncing (can be toggled while syncing)");
        new ToolTip().SetToolTip(_delay, "Delay this bridge's lights to line them up with the other bridge");
        new ToolTip().SetToolTip(_refresh, "Reload entertainment areas from the bridge");
        new ToolTip().SetToolTip(_settings, "Colour settings for this bridge: saturation and white balance");

        _enabled.CheckedChanged += (_, _) => { _b.Enabled = _enabled.Checked; BridgeEnabledChanged?.Invoke(_b); };
        _bri.ValueChanged += (_, _) => { _b.Brightness = _bri.Value; _briValue.Text = $"{_bri.Value}%"; SettingsChanged?.Invoke(_b); BrightnessChanged?.Invoke(_b); };
        _delay.ValueChanged += (_, _) => { _b.DelayMs = (int)_delay.Value; SettingsChanged?.Invoke(_b); };
        _area.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _area.SelectedItem is not EntertainmentArea a || a.Id == _b.EntertainmentAreaId) return;
            _b.EntertainmentAreaId = a.Id;
            _b.EntertainmentAreaName = a.Name;
            AreaChanged?.Invoke(_b);
        };
        _refresh.Click += async (_, _) => await LoadAreasAsync();
        _remove.Click += (_, _) => RemoveRequested?.Invoke(_b);
        _settings.Click += (_, _) => OpenSettings();
        Load += async (_, _) => await LoadAreasAsync();
    }

    private BridgeSettingsDialog? _settingsWindow;

    /// <summary>Open (or bring back) this bridge's settings window without blocking the main window.</summary>
    private void OpenSettings()
    {
        if (_settingsWindow is { IsDisposed: false })
        {
            if (_settingsWindow.WindowState == FormWindowState.Minimized) _settingsWindow.WindowState = FormWindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        var w = new BridgeSettingsDialog(_b, IsStreaming);
        if (FindForm() is { } main) w.Location = new Point(main.Left + Theme.Em(this, 4), main.Top + Theme.Em(this, 4));
        w.StartPosition = FormStartPosition.Manual;
        w.FormClosed += (_, _) =>
        {
            // Save either way: the window has already reverted on Cancel, and the file may hold
            // in-progress values if another setting was saved while it was open.
            SettingsChanged?.Invoke(_b);
            _settingsWindow = null;
            w.Dispose();
        };
        _settingsWindow = w;
        w.Show();
    }

    /// <summary>Close this bridge's settings window, reverting unsaved changes (used when the bridge is removed).</summary>
    public void CloseSettings() => _settingsWindow?.Close();

    public async Task LoadAreasAsync()
    {
        _loading = true;
        _area.Items.Clear();
        _area.Items.Add(string.IsNullOrEmpty(_b.EntertainmentAreaName) ? "Loading…" : _b.EntertainmentAreaName + " (loading…)");
        _area.SelectedIndex = 0;
        try
        {
            using var client = HueBridgeClient.For(_b);
            var areas = await client.GetEntertainmentAreasAsync();
            _area.Items.Clear();
            foreach (var a in areas) _area.Items.Add(a);
            var current = areas.FirstOrDefault(a => a.Id == _b.EntertainmentAreaId);
            if (current != null) _area.SelectedItem = current;
            else if (areas.Count > 0)
            {
                _area.SelectedIndex = 0;
                _b.EntertainmentAreaId = areas[0].Id;
                _b.EntertainmentAreaName = areas[0].Name;
                SettingsChanged?.Invoke(_b);
            }
            else _area.Items.Add("(no entertainment areas)");
        }
        catch (Exception ex)
        {
            _area.Items.Clear();
            _area.Items.Add("(bridge unreachable)");
            _area.SelectedIndex = 0;
            SetStatus("Unreachable", Theme.Error);
            Log.Write($"[{_b.Name}] could not load areas: {ex.Message}");
        }
        finally
        {
            _loading = false;
            Theme.FitCombo(_area, 12);
        }
    }

    public void ShowSession(BridgeSession? s, bool syncing)
    {
        if (s is null)
        {
            SetStatus(syncing && _b.Enabled ? "Not started" : (_b.Enabled ? "Ready" : "Off"), Theme.Muted);
            return;
        }
        var (text, color) = s.State switch
        {
            SessionState.Streaming => ($"● Streaming {s.SendFps:0} fps", Theme.Ok),
            SessionState.Starting => ("Connecting…", Theme.Warn),
            SessionState.Reconnecting => (s.StatusText, Theme.Warn),
            SessionState.Failed => ("⚠ " + s.StatusText, Theme.Error),
            _ => (_b.Enabled ? "Ready" : "Off", Theme.Muted)
        };
        SetStatus(text, color);
    }

    private void SetStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }

    private static FlowLayoutPanel Row() => new() { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
    private static Label Caption(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(10, 12, 2, 0) };
}
