using HueDualSync.Core;

namespace HueDualSync.UI;

public sealed class PairDialog : Form
{
    private readonly TextBox _ip = new() { Width = 160, PlaceholderText = "e.g. 10.0.0.235", Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _pair = Theme.Button("Pair");
    private readonly Button _cancel = Theme.Button("Cancel");
    private readonly Label _progress = new() { AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
    private CancellationTokenSource? _cts;

    public BridgeSettings? Result { get; private set; }

    public PairDialog()
    {
        Text = "Add bridge";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        _ip.Width = Theme.Em(this, 11);
        _progress.MaximumSize = new Size(Theme.Em(this, 28), 0);
        _cancel.DialogResult = DialogResult.Cancel;
        AcceptButton = _pair;
        CancelButton = _cancel;

        var intro = new Label
        {
            AutoSize = true, MaximumSize = new Size(Theme.Em(this, 28), 0),
            Text = "Enter the IP address of a Hue bridge or diyHue instance. After clicking Pair, press its link button " +
                   "(on the bridge, or the Link Button page in the diyHue web interface) within 30 seconds."
        };
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange([new Label { Text = "IP address", AutoSize = true, Margin = new Padding(3, 11, 3, 0) }, _ip, _pair, _cancel]);
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        stack.Controls.AddRange([intro, row, _progress]);
        Controls.Add(stack);

        _pair.Click += async (_, _) => await PairAsync();
        FormClosing += (_, _) => _cts?.Cancel();
    }

    private async Task PairAsync()
    {
        if (!System.Net.IPAddress.TryParse(_ip.Text.Trim(), out _))
        {
            _progress.Text = "Please enter a valid IP address.";
            return;
        }
        _pair.Enabled = _ip.Enabled = false;
        _cts = new CancellationTokenSource();
        try
        {
            Result = await Pairing.PairAsync(_ip.Text, msg => _progress.Text = msg, _cts.Token);
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _progress.Text = ex is HttpRequestException ? $"Couldn't reach a bridge at that address ({ex.Message})." : ex.Message;
            _pair.Enabled = _ip.Enabled = true;
        }
    }
}
