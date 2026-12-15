using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>
/// Per-bridge colour settings. Changes apply live (the sync engine reads the settings each frame);
/// Cancel (or closing the window) restores the values it was opened with. It is modeless and not owned by
/// the main window, so the main window can be minimised while it stays up (e.g. over a playing video).
/// </summary>
public sealed class BridgeSettingsDialog : Form
{
    // Typical on-screen colours (muted, as captured from films/games) to preview the effect on
    private static readonly Color[] Samples =
    [
        Color.FromArgb(178, 92, 70), Color.FromArgb(196, 160, 92), Color.FromArgb(96, 140, 90), Color.FromArgb(80, 140, 140),
        Color.FromArgb(70, 110, 160), Color.FromArgb(110, 90, 150), Color.FromArgb(160, 90, 130), Color.FromArgb(150, 150, 150),
    ];

    private readonly BridgeSettings _b;
    private readonly (int Overall, int R, int G, int B) _original;
    private readonly Panel _preview = new() { Margin = new Padding(3, 6, 3, 6) };
    private readonly List<Action> _resets = new();

    public BridgeSettingsDialog(BridgeSettings b)
    {
        _b = b;
        _original = (b.Saturation, b.SaturationRed, b.SaturationGreen, b.SaturationBlue);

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

        _preview.Size = new Size(Theme.Em(this, 30), Theme.Em(this, 4.4));
        _preview.Paint += PaintPreview;
        typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(_preview, true);

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.Add(Heading("Saturation"));
        stack.Controls.Add(Help("Overall saturation for this bridge's lights. 100% sends colours as captured; lower is more muted, higher is more vivid."));
        stack.Controls.Add(SliderRow("Overall", BridgeSettings.MaxSaturation, 50,
            () => _b.Saturation, v => _b.Saturation = v, Theme.Em(this, 20)));

        stack.Controls.Add(Heading("Per colour", top: 14));
        stack.Controls.Add(Help("Fine-tune colours your lights render weakly or too strongly. Each is multiplied on top of Overall; " +
                                "colours in between blend the two nearest (yellow = red + green, purple = red + blue)."));
        stack.Controls.Add(SliderRow("Red", BridgeSettings.MaxColourSaturation, 25,
            () => _b.SaturationRed, v => _b.SaturationRed = v, Theme.Em(this, 20), Color.FromArgb(235, 90, 90)));
        stack.Controls.Add(SliderRow("Green", BridgeSettings.MaxColourSaturation, 25,
            () => _b.SaturationGreen, v => _b.SaturationGreen = v, Theme.Em(this, 20), Color.FromArgb(90, 200, 110)));
        stack.Controls.Add(SliderRow("Blue", BridgeSettings.MaxColourSaturation, 25,
            () => _b.SaturationBlue, v => _b.SaturationBlue = v, Theme.Em(this, 20), Color.FromArgb(90, 150, 240)));

        stack.Controls.Add(new Label { Text = "Preview – top: as captured, bottom: as sent", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 12, 3, 0) });
        stack.Controls.Add(_preview);

        var reset = Theme.Button("Reset all to 100%");
        var ok = Theme.Button("OK");
        var cancel = Theme.Button("Cancel");
        // modeless: buttons close the window themselves (DialogResult alone only closes modal dialogs)
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = ok;
        CancelButton = cancel;
        var onTop = new CheckBox { Text = "Keep on top", AutoSize = true, Checked = true, Margin = new Padding(3, 10, 3, 0) };
        onTop.CheckedChanged += (_, _) => TopMost = onTop.Checked;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange([reset, new Label { Width = Theme.Em(this, 8) }, ok, cancel]);
        stack.Controls.Add(onTop);
        stack.Controls.Add(buttons);
        Controls.Add(stack);

        reset.Click += (_, _) => _resets.ForEach(r => r());
        FormClosed += (_, _) =>
        {
            if (DialogResult == DialogResult.OK) return;
            (_b.Saturation, _b.SaturationRed, _b.SaturationGreen, _b.SaturationBlue) = _original;
        };
    }

    /// <summary>Label + slider + value; writes to the bridge settings live (the sender picks it up next frame).</summary>
    private FlowLayoutPanel SliderRow(string caption, int max, int tick, Func<int> get, Action<int> set, int captionWidth, Color? accent = null)
    {
        var label = new Label { Text = caption, AutoSize = false, Width = Theme.Em(this, 4.5), Height = Theme.Em(this, 1.5), Margin = new Padding(3, 12, 6, 0) };
        if (accent is { } a) label.ForeColor = a;
        var slider = new TrackBar
        {
            Minimum = 0, Maximum = max, TickFrequency = tick, SmallChange = 5, LargeChange = tick, AutoSize = false,
            Width = captionWidth, Height = Theme.Em(this, 2.2), Value = Math.Clamp(get(), 0, max)
        };
        var value = new Label { AutoSize = true, Margin = new Padding(6, 12, 3, 0), Text = $"{slider.Value}%" };
        slider.ValueChanged += (_, _) =>
        {
            set(slider.Value);
            value.Text = $"{slider.Value}%";
            _preview.Invalidate();
        };
        _resets.Add(() => slider.Value = 100);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        row.Controls.AddRange([label, slider, value]);
        return row;
    }

    private Label Heading(string text, int top = 0) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), Margin = new Padding(3, top, 3, 4) };

    private Label Help(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(Theme.Em(this, 30), 0), ForeColor = Theme.Muted };

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int n = Samples.Length, w = _preview.Width / n, h = _preview.Height / 2;
        var tuning = SaturationTuning.From(_b);
        Span<float> rgb = stackalloc float[3];
        for (int i = 0; i < n; i++)
        {
            var c = Samples[i];
            using (var before = new SolidBrush(c)) g.FillRectangle(before, i * w, 0, w, h);
            rgb[0] = c.R / 255f; rgb[1] = c.G / 255f; rgb[2] = c.B / 255f;
            ScreenMapping.ApplySaturation(rgb, tuning);
            using var after = new SolidBrush(Color.FromArgb((int)(rgb[0] * 255), (int)(rgb[1] * 255), (int)(rgb[2] * 255)));
            g.FillRectangle(after, i * w, h, w, h);
        }
    }
}
