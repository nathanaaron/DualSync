using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>
/// Per-bridge colour settings. An "Adjust" choice at the top picks all lights (the bridge's values) or one
/// light (its own values, applied on top); the Saturation and White balance sections then show and edit
/// that choice. Changes apply live (the sync engine reads the settings each frame); Cancel (or closing the
/// window) restores the values it was opened with. Modeless and not owned by the main window, so the main
/// window can be minimised while it stays up (e.g. over a playing video).
/// </summary>
public sealed class BridgeSettingsDialog : Form
{
    // Typical on-screen colours (muted, as captured from films/games) to preview the effect on
    private static readonly Color[] Samples =
    [
        Color.FromArgb(178, 92, 70), Color.FromArgb(196, 160, 92), Color.FromArgb(96, 140, 90), Color.FromArgb(80, 140, 140),
        Color.FromArgb(70, 110, 160), Color.FromArgb(110, 90, 150), Color.FromArgb(160, 90, 130), Color.FromArgb(150, 150, 150),
    ];

    // Sections work as an accordion (one open at a time, so the window fits on screen); remembered while the app runs
    private static string _openSection = "Saturation";

    private readonly BridgeSettings _b;
    private readonly Func<bool> _isStreaming;
    private readonly LightAdjust _originalBridge;
    private readonly Dictionary<string, LightAdjust> _originalLights;
    private readonly ComboBox _targetBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(3, 8, 3, 3) };
    private readonly Label _targetHint = new() { AutoSize = true, Margin = new Padding(3, 0, 3, 4) };
    private string? _target;          // null = all lights (bridge-wide), else a light's entertainment id
    private string _targetName = "All lights";
    private readonly List<Action> _refreshers = new();
    private bool _refreshing;
    private readonly Panel _preview = new() { Margin = new Padding(3, 6, 3, 6) };
    private readonly Panel _whiteSwatch = new() { Margin = new Padding(3, 6, 3, 6), BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _whiteHint = new() { AutoSize = true, Margin = new Padding(3, 4, 3, 0) };
    private readonly System.Windows.Forms.Timer _whiteRelease = new() { Interval = 700 };
    private readonly Button _reset = Theme.Button("Reset everything");
    private bool _mouseHeld;
    private bool _relabeling;
    private readonly Button _flash = Theme.Button("Flash");
    private CancellationTokenSource? _blink;

    public BridgeSettingsDialog(BridgeSettings b, Func<bool> isStreaming)
    {
        _b = b;
        _isStreaming = isStreaming;
        _originalBridge = b.GetAdjust(null);
        _originalLights = b.Lights;

        Text = $"{b.Name} – settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ShowInTaskbar = true;
        TopMost = true;
        Icon = Theme.AppIcon(new Size(Theme.Em(this, 2), Theme.Em(this, 2)));
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        int sliderWidth = Theme.Em(this, 20);
        _preview.Size = new Size(Theme.Em(this, 30), Theme.Em(this, 4.4));
        _preview.Paint += PaintPreview;
        _whiteSwatch.Size = new Size(Theme.Em(this, 30), Theme.Em(this, 2.2));
        _whiteSwatch.Paint += PaintWhite;
        foreach (var p in new[] { _preview, _whiteSwatch })
            typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(p, true);

        // --- What to adjust
        var targetRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 0) };
        targetRow.Controls.AddRange([new Label { Text = "Adjust", AutoSize = false, Width = Theme.Em(this, 4.5), Height = Theme.Em(this, 1.5),
                                                 Margin = new Padding(3, 11, 6, 0), Font = new Font(Font, FontStyle.Bold) }, _targetBox, _flash]);
        _flash.Margin = new Padding(8, 6, 3, 3);
        _flash.Enabled = false;
        _flash.Click += (_, _) => { if (_targetBox.SelectedItem is LightChoice { Id: not null } c) IdentifyLight(c); };

        // --- Saturation
        var saturation = new CollapsibleSection("Saturation");
        saturation.Body.Controls.Add(Help("100% sends colours as captured; lower is more muted, higher is more vivid."));
        saturation.Body.Controls.Add(SliderRow("Overall", 0, BridgeSettings.MaxSaturation, 50, 5, () => Cur.Saturation, v => Update(Cur with { Saturation = v }), sliderWidth));
        saturation.Body.Controls.Add(SubHeading("Per colour"));
        saturation.Body.Controls.Add(Help("Fine-tune colours your lights render weakly or too strongly. Each is multiplied on top of Overall; " +
                                          "colours in between blend the two nearest (yellow = red + green, purple = red + blue)."));
        saturation.Body.Controls.Add(SliderRow("Red", 0, BridgeSettings.MaxColourSaturation, 25, 5, () => Cur.SaturationRed, v => Update(Cur with { SaturationRed = v }), sliderWidth, Red));
        saturation.Body.Controls.Add(SliderRow("Green", 0, BridgeSettings.MaxColourSaturation, 25, 5, () => Cur.SaturationGreen, v => Update(Cur with { SaturationGreen = v }), sliderWidth, Green));
        saturation.Body.Controls.Add(SliderRow("Blue", 0, BridgeSettings.MaxColourSaturation, 25, 5, () => Cur.SaturationBlue, v => Update(Cur with { SaturationBlue = v }), sliderWidth, Blue));
        saturation.Body.Controls.Add(Caption("Preview – top: as captured, bottom: as sent"));
        saturation.Body.Controls.Add(_preview);

        // --- White balance
        var white = new CollapsibleSection("White balance");
        white.Body.Controls.Add(Help("While you adjust a slider, this bridge's lights show white (each with its own balance) so you can " +
                                     "match them; they return to the picture when you let go."));
        white.Body.Controls.Add(SliderRow("Temperature", -BridgeSettings.MaxShift, BridgeSettings.MaxShift, 25, 2, () => Cur.Temperature,
                                          v => Update(Cur with { Temperature = v }), sliderWidth, whitePreview: true,
                                          format: v => v == 0 ? "neutral" : v > 0 ? $"+{v} warmer" : $"{v} cooler"));
        white.Body.Controls.Add(SliderRow("Tint", -BridgeSettings.MaxShift, BridgeSettings.MaxShift, 25, 2, () => Cur.Tint,
                                          v => Update(Cur with { Tint = v }), sliderWidth, whitePreview: true,
                                          format: v => v == 0 ? "neutral" : v > 0 ? $"+{v} magenta" : $"{v} green"));
        var advanced = new CollapsibleSection("Advanced: red / green / blue gain", small: true);
        advanced.Body.Controls.Add(Help("For a single weak colour channel. Multiplied on top of temperature and tint."));
        advanced.Body.Controls.Add(SliderRow("Red", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, 2, () => Cur.WhiteRed, v => Update(Cur with { WhiteRed = v }), sliderWidth - Theme.Em(this, 1), Red, whitePreview: true));
        advanced.Body.Controls.Add(SliderRow("Green", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, 2, () => Cur.WhiteGreen, v => Update(Cur with { WhiteGreen = v }), sliderWidth - Theme.Em(this, 1), Green, whitePreview: true));
        advanced.Body.Controls.Add(SliderRow("Blue", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, 2, () => Cur.WhiteBlue, v => Update(Cur with { WhiteBlue = v }), sliderWidth - Theme.Em(this, 1), Blue, whitePreview: true));
        advanced.SetExpanded(Cur.WhiteRed != 100 || Cur.WhiteGreen != 100 || Cur.WhiteBlue != 100);
        white.Body.Controls.Add(advanced);
        white.Body.Controls.Add(Caption("White as sent"));
        white.Body.Controls.Add(_whiteSwatch);
        white.Body.Controls.Add(_whiteHint);

        // --- Buttons
        var ok = Theme.Button("OK");
        var cancel = Theme.Button("Cancel");
        // modeless: buttons close the window themselves (DialogResult alone only closes modal dialogs)
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = ok;
        CancelButton = cancel;
        var onTop = new CheckBox { Text = "Keep on top", AutoSize = true, Checked = true, Margin = new Padding(3, 12, 3, 0) };
        onTop.CheckedChanged += (_, _) => TopMost = onTop.Checked;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([_reset, new Label { Width = Theme.Em(this, 8) }, ok, cancel]);

        var sections = new[] { saturation, white };
        foreach (var section in sections)
            section.Toggled += (opened, open) =>
            {
                if (!open) return;
                _openSection = opened.Title;
                foreach (var other in sections) if (other != opened) other.SetExpanded(false);
            };
        foreach (var section in sections) section.SetExpanded(section.Title == _openSection);

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.AddRange([targetRow, _targetHint, saturation, white, onTop, buttons]);
        Controls.Add(stack);

        _reset.Click += (_, _) =>
        {
            if (_target is null) { _b.SetAdjust(null, LightAdjust.Neutral); _b.Lights = new(); }
            else _b.SetAdjust(_target, LightAdjust.Neutral);
            RefreshSliders();
            RelabelTargets();
        };
        _targetBox.Items.Add(Choice(null, "All lights"));
        _targetBox.SelectedIndex = 0;
        Theme.FitCombo(_targetBox, 16);
        _targetBox.SelectedIndexChanged += (_, _) =>
        {
            if (_relabeling || _targetBox.SelectedItem is not LightChoice c) return;
            _target = c.Id;
            _targetName = c.Name;
            _flash.Enabled = c.Id is not null;
            if (c.Id is not null) IdentifyLight(c);
            RefreshSliders();
            UpdateTargetText();
            UpdateWhiteHint(false);
        };
        Shown += async (_, _) => await LoadLightsAsync();
        _whiteRelease.Tick += (_, _) => { if (!_mouseHeld) SetWhitePreview(false); };
        FormClosing += (_, _) => SetWhitePreview(false);   // never leave the lights stuck on white
        FormClosed += (_, _) =>
        {
            _whiteRelease.Dispose();
            _b.Identify = null;
            if (DialogResult != DialogResult.OK)
            {
                _b.SetAdjust(null, _originalBridge);
                _b.Lights = _originalLights;
            }
        };
        UpdateTargetText();
        UpdateWhiteHint(false);
    }

    private static Color Red => Color.FromArgb(235, 90, 90);
    private static Color Green => Color.FromArgb(90, 200, 110);
    private static Color Blue => Color.FromArgb(90, 150, 240);

    /// <summary>The values of whatever is chosen under Adjust.</summary>
    private LightAdjust Cur => _b.GetAdjust(_target);

    private void Update(LightAdjust a)
    {
        if (a == Cur) return;
        _b.SetAdjust(_target, a);
        RelabelTargets();
    }

    private void UpdateTargetText()
    {
        _targetHint.Text = _target is null
            ? "Every light on this bridge. Choose a light to fine-tune it on top of these values."
            : $"Only {_targetName} (it flashes when picked), on top of the All lights values.";
        _targetHint.ForeColor = Theme.Muted;
        _reset.Text = _target is null ? "Reset everything" : $"Reset {_targetName}";
    }

    private void RefreshSliders()
    {
        _refreshing = true;
        try { _refreshers.ForEach(r => r()); }
        finally { _refreshing = false; }
        _preview.Invalidate();
        _whiteSwatch.Invalidate();
    }

    /// <summary>Re-draw the light names so the "adjusted" marker follows changes.</summary>
    private void RelabelTargets()
    {
        _relabeling = true;
        try
        {
            for (int i = 0; i < _targetBox.Items.Count; i++)
            {
                var item = (LightChoice)_targetBox.Items[i]!;
                var fresh = Choice(item.Id, item.Name, item.V1Id);
                if (fresh.Text == item.Text) continue;
                bool selected = _targetBox.SelectedIndex == i;
                _targetBox.Items[i] = fresh;
                if (selected && _targetBox.SelectedIndex != i) _targetBox.SelectedIndex = i;
            }
        }
        finally { _relabeling = false; }
    }

    /// <summary>Fill the Adjust list with this bridge's lights in its current entertainment area.</summary>
    private async Task LoadLightsAsync()
    {
        try
        {
            using var client = HueBridgeClient.For(_b);
            var area = (await client.GetEntertainmentAreasAsync()).FirstOrDefault(a => a.Id == _b.EntertainmentAreaId);
            if (area is null || IsDisposed) return;
            var lights = await client.GetLightsAsync(area);
            if (IsDisposed) return;
            foreach (var l in lights) _targetBox.Items.Add(Choice(l.Id, l.Name, l.V1Id));
            Theme.FitCombo(_targetBox, 16);
        }
        catch (Exception ex)
        {
            Log.Write($"[{_b.Name}] could not load lights for per-light settings: {ex.Message}");
        }
    }

    /// <summary>An entry of the Adjust list; <see cref="Text"/> marks lights that have their own values.</summary>
    private sealed record LightChoice(string? Id, string Name, string Text, string V1Id)
    {
        public override string ToString() => Text;
    }

    private LightChoice Choice(string? id, string name, string v1Id = "") =>
        new(id, name, id is not null && _b.Lights.ContainsKey(id) ? $"{name}  (adjusted)" : name, v1Id);

    /// <summary>
    /// Flash a light so it can be found: through the stream while syncing (light commands are ignored then),
    /// otherwise with ordinary light commands that put its previous state back afterwards.
    /// </summary>
    private async void IdentifyLight(LightChoice c)
    {
        if (_isStreaming())
        {
            _b.Identify = new IdentifyRequest(c.Id!, System.Diagnostics.Stopwatch.GetTimestamp());
            return;
        }
        if (c.V1Id == "") return;
        _blink?.Cancel();
        var cts = _blink = new CancellationTokenSource();
        try
        {
            using var client = HueBridgeClient.For(_b);
            await client.BlinkLightAsync(c.V1Id, 3, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Write($"[{_b.Name}] could not flash {c.Name}: {ex.Message}"); }
    }

    /// <summary>Label + slider + value; writes to the bridge settings live (the sender picks it up next frame).</summary>
    private FlowLayoutPanel SliderRow(string caption, int min, int max, int tick, int small, Func<int> get, Action<int> set, int width,
                                      Color? accent = null, bool whitePreview = false, Func<int, string>? format = null)
    {
        format ??= v => $"{v}%";
        var label = new Label { Text = caption, AutoSize = false, Width = Theme.Em(this, 6.5), Height = Theme.Em(this, 1.5), Margin = new Padding(3, 12, 6, 0) };
        if (accent is { } a) label.ForeColor = a;
        var slider = new TrackBar
        {
            Minimum = min, Maximum = max, TickFrequency = tick, SmallChange = small, LargeChange = tick, AutoSize = false,
            Width = width, Height = Theme.Em(this, 2.2), Value = Math.Clamp(get(), min, max)
        };
        var value = new Label { AutoSize = true, Margin = new Padding(6, 12, 3, 0), Text = format(slider.Value) };
        slider.ValueChanged += (_, _) =>
        {
            value.Text = format(slider.Value);
            if (_refreshing) return;   // showing another light's values, not a user change
            set(slider.Value);
            _preview.Invalidate();
            _whiteSwatch.Invalidate();
            if (whitePreview && !_mouseHeld && slider.Focused)
            {
                // keyboard / mouse wheel: show white until shortly after the last change
                SetWhitePreview(true);
                _whiteRelease.Stop();
                _whiteRelease.Start();
            }
        };
        if (whitePreview)
        {
            slider.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { _mouseHeld = true; SetWhitePreview(true); } };
            slider.MouseUp += (_, _) => { _mouseHeld = false; SetWhitePreview(false); };
            slider.MouseCaptureChanged += (_, _) => { if (_mouseHeld && !slider.Capture) { _mouseHeld = false; SetWhitePreview(false); } };
        }
        _refreshers.Add(() => slider.Value = Math.Clamp(get(), min, max));
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        row.Controls.AddRange([label, slider, value]);
        return row;
    }

    private void SetWhitePreview(bool on)
    {
        if (_b.WhitePreview == on) return;
        _b.WhitePreview = on;
        UpdateWhiteHint(on);
    }

    private void UpdateWhiteHint(bool adjusting)
    {
        bool streaming = _isStreaming();
        (_whiteHint.Text, _whiteHint.ForeColor) = (adjusting, streaming) switch
        {
            (true, true) => (_target is null ? "● Lights showing white – let go to return to sync"
                                             : $"● Lights showing white – compare {_targetName} with the others", Theme.Ok),
            (true, false) => ("Start sync to see white on this bridge's lights", Theme.Warn),
            (false, true) => ("Hold a slider to show white on this bridge's lights", Theme.Muted),
            _ => ("Start sync to see white on this bridge's lights while adjusting", Theme.Muted),
        };
    }

    private Label SubHeading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 2) };

    private Label Help(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(Theme.Em(this, 30), 0), ForeColor = Theme.Muted };

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 12, 3, 0) };

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int n = Samples.Length, w = _preview.Width / n, h = _preview.Height / 2;
        var sat = SaturationTuning.From(_b, _target);
        var wb = WhiteBalance.From(_b, _target);
        Span<float> rgb = stackalloc float[3], outRgb = stackalloc float[3];
        for (int i = 0; i < n; i++)
        {
            var c = Samples[i];
            using (var before = new SolidBrush(c)) g.FillRectangle(before, i * w, 0, w, h);
            rgb[0] = c.R / 255f; rgb[1] = c.G / 255f; rgb[2] = c.B / 255f;
            ScreenMapping.ComposeOutput(rgb, outRgb, sat, wb, 1f, showWhite: false);
            using var after = new SolidBrush(ToColor(outRgb));
            g.FillRectangle(after, i * w, h, w, h);
        }
    }

    private void PaintWhite(object? sender, PaintEventArgs e)
    {
        Span<float> rgb = stackalloc float[3];
        ScreenMapping.ComposeOutput(stackalloc float[3], rgb, default, WhiteBalance.From(_b, _target), 1f, showWhite: true);
        using var brush = new SolidBrush(ToColor(rgb));
        e.Graphics.FillRectangle(brush, _whiteSwatch.ClientRectangle);
    }

    private static Color ToColor(ReadOnlySpan<float> rgb) =>
        Color.FromArgb((int)(rgb[0] * 255), (int)(rgb[1] * 255), (int)(rgb[2] * 255));
}

/// <summary>A heading that shows or hides the controls below it.</summary>
public sealed class CollapsibleSection : FlowLayoutPanel
{
    private readonly Button _header;
    public string Title { get; }
    public FlowLayoutPanel Body { get; } = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(14, 0, 0, 4) };
    /// <summary>Raised when the user opens or closes the section.</summary>
    public event Action<CollapsibleSection, bool>? Toggled;

    public CollapsibleSection(string title, bool small = false)
    {
        Title = title;
        FlowDirection = FlowDirection.TopDown;
        AutoSize = true;
        WrapContents = false;
        Margin = new Padding(0, 0, 0, 6);
        _header = new Button
        {
            AutoSize = true, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, small ? 9f : 10.5f, FontStyle.Bold),
            Padding = new Padding(2, 4, 12, 4), Margin = new Padding(0, 4, 0, 2), Cursor = Cursors.Hand
        };
        _header.FlatAppearance.BorderSize = 0;
        _header.Click += (_, _) =>
        {
            SetExpanded(!Body.Visible);
            Toggled?.Invoke(this, Body.Visible);
        };
        Controls.AddRange([_header, Body]);
        SetExpanded(true);
    }

    public void SetExpanded(bool open)
    {
        Body.Visible = open;
        _header.Text = (open ? "▾  " : "▸  ") + Title;
    }
}
