namespace HueDualSync.UI;

/// <summary>
/// An on/off switch (rounded track with a sliding knob). Clicking does not change <see cref="CheckBox.Checked"/>
/// by itself; it raises <see cref="Toggled"/> with the requested state, so the owner can act and then set it.
/// </summary>
public sealed class ToggleSwitch : CheckBox
{
    private static readonly Color OnColour = Color.FromArgb(0xA4, 0x7F, 0xE8);   // the icon's purple

    /// <summary>Raised when the user asks to switch; the argument is the requested state.</summary>
    public event Action<bool>? Toggled;

    public ToggleSwitch()
    {
        AutoCheck = false;
        AutoSize = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Enabled) Toggled?.Invoke(!Checked);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        Invalidate();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float h = Height - 4, w = Math.Min(Width - 4, h * 2), x = 2, y = 2;
        var track = Checked ? OnColour : Theme.IsDark ? Color.FromArgb(90, 90, 90) : Color.FromArgb(185, 185, 185);
        if (!Enabled) track = Color.FromArgb(120, track);
        using (var path = Rounded(x, y, w, h))
        using (var brush = new SolidBrush(track))
            g.FillPath(brush, path);
        float knob = h - 6, kx = Checked ? x + w - knob - 3 : x + 3;
        using (var brush = new SolidBrush(Enabled ? Color.White : Color.FromArgb(200, 200, 200)))
            g.FillEllipse(brush, kx, y + 3, knob, knob);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Theme.Muted) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
            using (var path = Rounded(x - 1, y - 1, w + 2, h + 2))
                g.DrawPath(pen, path);
    }

    private static System.Drawing.Drawing2D.GraphicsPath Rounded(float x, float y, float w, float h)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        p.AddArc(x, y, h, h, 90, 180);
        p.AddArc(x + w - h, y, h, h, 270, 180);
        p.CloseFigure();
        return p;
    }
}
