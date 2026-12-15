using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>
/// Per-bridge colour settings. Changes apply live (the sync engine reads the settings each frame);
/// Cancel restores the values the dialog was opened with.
/// </summary>
public sealed class BridgeSettingsDialog : Form
{
    // Typical on-screen colours (muted, as captured from films/games) to preview the effect on
    private static readonly Color[] Samples =
    [
        Color.FromArgb(178, 92, 70), Color.FromArgb(196, 160, 92), Color.FromArgb(96, 140, 90),
        Color.FromArgb(70, 120, 150), Color.FromArgb(110, 90, 150), Color.FromArgb(150, 150, 150),
    ];

    private readonly BridgeSettings _b;
    private readonly int _originalSaturation;
    private readonly TrackBar _sat = new() { Minimum = 0, Maximum = 200, TickFrequency = 25, SmallChange = 5, LargeChange = 25, AutoSize = false };
    private readonly Label _satValue = new() { AutoSize = true, Margin = new Padding(6, 12, 3, 0) };
    private readonly Panel _preview = new() { Margin = new Padding(3, 10, 3, 6) };

    public BridgeSettingsDialog(BridgeSettings b)
    {
        _b = b;
        _originalSaturation = b.Saturation;

        Text = $"{b.Name} – settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        _sat.Width = Theme.Em(this, 18);
        _sat.Height = Theme.Em(this, 2.2);
        _sat.Value = Math.Clamp(b.Saturation, 0, 200);
        _preview.Size = new Size(Theme.Em(this, 26), Theme.Em(this, 4.4));
        _preview.Paint += PaintPreview;
        typeof(Panel).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(_preview, true);

        var heading = new Label { Text = "Colour", AutoSize = true, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), Margin = new Padding(3, 0, 3, 6) };
        var help = new Label
        {
            AutoSize = true, MaximumSize = new Size(Theme.Em(this, 26), 0), ForeColor = Theme.Muted,
            Text = "Saturation for this bridge's lights. 100% sends colours as captured; lower is more muted, " +
                   "higher is more vivid. Changes apply immediately while syncing."
        };
        var satRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        satRow.Controls.AddRange([new Label { Text = "Saturation", AutoSize = true, Margin = new Padding(3, 12, 6, 0) }, _sat, _satValue]);
        var previewCaption = new Label { Text = "Preview – top: as captured, bottom: as sent", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 6, 3, 0) };

        var reset = Theme.Button("Reset to 100%");
        var ok = Theme.Button("OK");
        var cancel = Theme.Button("Cancel");
        ok.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange([reset, new Label { Width = Theme.Em(this, 4) }, ok, cancel]);

        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.AddRange([heading, help, satRow, previewCaption, _preview, buttons]);
        Controls.Add(stack);

        _sat.ValueChanged += (_, _) => Apply();
        reset.Click += (_, _) => _sat.Value = 100;
        FormClosed += (_, _) => { if (DialogResult != DialogResult.OK) _b.Saturation = _originalSaturation; };
        Apply();
    }

    private void Apply()
    {
        _b.Saturation = _sat.Value;   // live: the sender thread picks this up on its next frame
        _satValue.Text = $"{_sat.Value}%";
        _preview.Invalidate();
    }

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int n = Samples.Length, w = _preview.Width / n, h = _preview.Height / 2;
        Span<float> rgb = stackalloc float[3];
        for (int i = 0; i < n; i++)
        {
            var c = Samples[i];
            using (var before = new SolidBrush(c)) g.FillRectangle(before, i * w, 0, w, h);
            rgb[0] = c.R / 255f; rgb[1] = c.G / 255f; rgb[2] = c.B / 255f;
            ScreenMapping.ApplySaturation(rgb, _sat.Value / 100f);
            using var after = new SolidBrush(Color.FromArgb((int)(rgb[0] * 255), (int)(rgb[1] * 255), (int)(rgb[2] * 255)));
            g.FillRectangle(after, i * w, h, w, h);
        }
    }
}
