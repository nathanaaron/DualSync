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

        var ok = Theme.Button("OK");
        var cancel = Theme.Button("Cancel");
        ok.Click += (_, _) =>
        {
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
        stack.Controls.Add(buttons);
        Controls.Add(stack);
    }

    private static CheckBox Check(string text, bool on) =>
        new() { Text = text, Checked = on, AutoSize = true, Margin = new Padding(16, 4, 3, 2) };

    private Label Heading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold), Margin = new Padding(3, 0, 3, 4) };

    private Label SubHeading(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 12, 3, 2) };

    private Label Help(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(Theme.Em(this, 26), 0), ForeColor = Theme.Muted };
}
