using HueDualSync.Core;

namespace HueDualSync.UI;

/// <summary>Colour mode and shared control styling.</summary>
public static class Theme
{
    public static void Apply(AppTheme theme)
    {
#pragma warning disable WFO5001 // colour mode API may be flagged experimental
        Application.SetColorMode(theme switch
        {
            AppTheme.Light => SystemColorMode.Classic,
            AppTheme.System => SystemColorMode.System,
            _ => SystemColorMode.Dark
        });
#pragma warning restore WFO5001
    }

    public static bool IsDark
    {
#pragma warning disable WFO5001
        get => Application.IsDarkModeEnabled;
#pragma warning restore WFO5001
    }

    // Status colours tuned for contrast on both backgrounds
    public static Color Ok => IsDark ? Color.FromArgb(87, 204, 125) : Color.ForestGreen;
    public static Color Warn => IsDark ? Color.FromArgb(232, 180, 80) : Color.DarkGoldenrod;
    public static Color Error => IsDark ? Color.FromArgb(240, 110, 110) : Color.Firebrick;
    public static Color Muted => SystemColors.GrayText;

    /// <summary>Load the embedded app icon at a given size (the .ico holds 16–256 px frames).</summary>
    public static Icon AppIcon(Size size)
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("HueDualSync.app.ico")
                           ?? throw new InvalidOperationException("App icon resource missing");
        return new Icon(stream, size);
    }

    /// <summary>A length in units of the control's text height, so layouts follow display scaling.</summary>
    public static int Em(Control c, double n) => (int)Math.Round(c.Font.Height * n);

    /// <summary>Make a drop-down wide enough for its longest item.</summary>
    public static void FitCombo(ComboBox box, double minEm = 6)
    {
        int widest = 0;
        foreach (var item in box.Items)
            widest = Math.Max(widest, TextRenderer.MeasureText(box.GetItemText(item), box.Font).Width);
        box.Width = Math.Max(Em(box, minEm), widest + SystemInformation.VerticalScrollBarWidth + Em(box, 1.2));
        box.DropDownWidth = box.Width;
    }

    /// <summary>A standard auto-sized button with comfortable padding.</summary>
    public static Button Button(string text, bool primary = false)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = primary ? new Padding(22, 8, 22, 8) : new Padding(14, 5, 14, 5),
            Margin = new Padding(4),
            MinimumSize = new Size(primary ? 160 : 0, primary ? 44 : 32),
        };
        if (primary) b.Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 11f, FontStyle.Bold);
        return b;
    }
}
