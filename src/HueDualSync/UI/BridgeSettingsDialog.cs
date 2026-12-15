using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>
/// Per-bridge colour settings in collapsible sections. Changes apply live (the sync engine reads the
/// settings each frame); Cancel (or closing the window) restores the values it was opened with.
/// It is modeless and not owned by the main window, so the main window can be minimised while it stays
/// up (e.g. over a playing video).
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
    private readonly int[] _original;
    private readonly Panel _preview = new() { Margin = new Padding(3, 6, 3, 6) };
    private readonly Panel _whiteSwatch = new() { Margin = new Padding(3, 6, 3, 6), BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _whiteHint = new() { AutoSize = true, Margin = new Padding(3, 4, 3, 0) };
    private readonly List<Action> _resets = new();
    private readonly System.Windows.Forms.Timer _whiteRelease = new() { Interval = 700 };
    private bool _mouseHeld;

    public BridgeSettingsDialog(BridgeSettings b, Func<bool> isStreaming)
    {
        _b = b;
        _isStreaming = isStreaming;
        _original = Snapshot();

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

        // --- Saturation
        var saturation = new CollapsibleSection("Saturation");
        saturation.Body.Controls.Add(Help("Overall saturation for this bridge's lights. 100% sends colours as captured; lower is more muted, higher is more vivid."));
        saturation.Body.Controls.Add(SliderRow("Overall", 0, BridgeSettings.MaxSaturation, 50, () => _b.Saturation, v => _b.Saturation = v, sliderWidth));
        saturation.Body.Controls.Add(SubHeading("Per colour"));
        saturation.Body.Controls.Add(Help("Fine-tune colours your lights render weakly or too strongly. Each is multiplied on top of Overall; " +
                                          "colours in between blend the two nearest (yellow = red + green, purple = red + blue)."));
        saturation.Body.Controls.Add(SliderRow("Red", 0, BridgeSettings.MaxColourSaturation, 25, () => _b.SaturationRed, v => _b.SaturationRed = v, sliderWidth, Red));
        saturation.Body.Controls.Add(SliderRow("Green", 0, BridgeSettings.MaxColourSaturation, 25, () => _b.SaturationGreen, v => _b.SaturationGreen = v, sliderWidth, Green));
        saturation.Body.Controls.Add(SliderRow("Blue", 0, BridgeSettings.MaxColourSaturation, 25, () => _b.SaturationBlue, v => _b.SaturationBlue = v, sliderWidth, Blue));
        saturation.Body.Controls.Add(Caption("Preview – top: as captured, bottom: as sent"));
        saturation.Body.Controls.Add(_preview);

        // --- White balance
        var white = new CollapsibleSection("White balance");
        white.Body.Controls.Add(Help("How much red, green and blue this bridge's lights get. While you adjust a slider, this bridge's lights " +
                                     "show white so you can match them to your other lights; they return to the picture when you let go."));
        white.Body.Controls.Add(SliderRow("Red", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, () => _b.WhiteRed, v => _b.WhiteRed = v, sliderWidth, Red, whitePreview: true));
        white.Body.Controls.Add(SliderRow("Green", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, () => _b.WhiteGreen, v => _b.WhiteGreen = v, sliderWidth, Green, whitePreview: true));
        white.Body.Controls.Add(SliderRow("Blue", BridgeSettings.MinWhite, BridgeSettings.MaxWhite, 10, () => _b.WhiteBlue, v => _b.WhiteBlue = v, sliderWidth, Blue, whitePreview: true));
        white.Body.Controls.Add(Caption("White as sent"));
        white.Body.Controls.Add(_whiteSwatch);
        white.Body.Controls.Add(_whiteHint);

        // --- Buttons
        var reset = Theme.Button("Reset all to 100%");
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
        buttons.Controls.AddRange([reset, new Label { Width = Theme.Em(this, 8) }, ok, cancel]);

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
        stack.Controls.AddRange([saturation, white, onTop, buttons]);
        Controls.Add(stack);

        reset.Click += (_, _) => _resets.ForEach(r => r());
        _whiteRelease.Tick += (_, _) => { if (!_mouseHeld) SetWhitePreview(false); };
        FormClosing += (_, _) => SetWhitePreview(false);   // never leave the lights stuck on white
        FormClosed += (_, _) =>
        {
            _whiteRelease.Dispose();
            if (DialogResult != DialogResult.OK) Restore(_original);
        };
        UpdateWhiteHint(false);
    }

    private static Color Red => Color.FromArgb(235, 90, 90);
    private static Color Green => Color.FromArgb(90, 200, 110);
    private static Color Blue => Color.FromArgb(90, 150, 240);

    private int[] Snapshot() =>
        [_b.Saturation, _b.SaturationRed, _b.SaturationGreen, _b.SaturationBlue, _b.WhiteRed, _b.WhiteGreen, _b.WhiteBlue];

    private void Restore(int[] v) =>
        (_b.Saturation, _b.SaturationRed, _b.SaturationGreen, _b.SaturationBlue, _b.WhiteRed, _b.WhiteGreen, _b.WhiteBlue) =
        (v[0], v[1], v[2], v[3], v[4], v[5], v[6]);

    /// <summary>Label + slider + value; writes to the bridge settings live (the sender picks it up next frame).</summary>
    private FlowLayoutPanel SliderRow(string caption, int min, int max, int tick, Func<int> get, Action<int> set, int width,
                                      Color? accent = null, bool whitePreview = false)
    {
        var label = new Label { Text = caption, AutoSize = false, Width = Theme.Em(this, 4.5), Height = Theme.Em(this, 1.5), Margin = new Padding(3, 12, 6, 0) };
        if (accent is { } a) label.ForeColor = a;
        var slider = new TrackBar
        {
            Minimum = min, Maximum = max, TickFrequency = tick, SmallChange = 5, LargeChange = tick, AutoSize = false,
            Width = width, Height = Theme.Em(this, 2.2), Value = Math.Clamp(get(), min, max)
        };
        var value = new Label { AutoSize = true, Margin = new Padding(6, 12, 3, 0), Text = $"{slider.Value}%" };
        slider.ValueChanged += (_, _) =>
        {
            set(slider.Value);
            value.Text = $"{slider.Value}%";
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
        _resets.Add(() => slider.Value = Math.Clamp(100, min, max));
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
            (true, true) => ("● Lights showing white – let go to return to sync", Theme.Ok),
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
        var sat = SaturationTuning.From(_b);
        var wb = WhiteBalance.From(_b);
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
        ScreenMapping.ComposeOutput(stackalloc float[3], rgb, default, WhiteBalance.From(_b), 1f, showWhite: true);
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

    public CollapsibleSection(string title)
    {
        Title = title;
        FlowDirection = FlowDirection.TopDown;
        AutoSize = true;
        WrapContents = false;
        Margin = new Padding(0, 0, 0, 6);
        _header = new Button
        {
            AutoSize = true, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 10.5f, FontStyle.Bold),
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
