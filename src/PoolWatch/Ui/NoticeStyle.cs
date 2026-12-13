namespace PoolWatch.Ui;

/// <summary>Shared presentation for the two interactive notices. Their focus and lifetime rules stay separate.</summary>
internal static class NoticeStyle
{
    public static void Apply(Form window)
    {
        window.FormBorderStyle = FormBorderStyle.FixedSingle;
        window.MaximizeBox = window.MinimizeBox = false;
        window.ShowInTaskbar = true;
        window.StartPosition = FormStartPosition.Manual;
        window.Font = NoticeWindow.NoticeFont;
        window.BackColor = SystemColors.Window;
        window.ForeColor = SystemColors.WindowText;
        window.ClientSize = window.LogicalToDeviceUnits(new Size(446, 186));
        window.Padding = new Padding(window.LogicalToDeviceUnits(16), window.LogicalToDeviceUnits(12),
            window.LogicalToDeviceUnits(16), window.LogicalToDeviceUnits(12));
    }

    public static TextBox Body() => new()
    {
        Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill,
        BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText, TabStop = false
    };

    public static FlowLayoutPanel Actions() => new()
    {
        Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
        WrapContents = true, Padding = new Padding(0, 6, 0, 0)
    };

    public static Button Choice(Form owner, string label, bool primary)
    {
        var button = new Button
        {
            Text = label, AutoSize = true, MinimumSize = owner.LogicalToDeviceUnits(new Size(122, 34)),
            Margin = new Padding(owner.LogicalToDeviceUnits(8), 0, 0, 0), UseVisualStyleBackColor = true,
        };
        if (primary && !SystemInformation.HighContrast)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.ForeColor = Color.White;
            button.BackColor = UiColors.Accent;
            button.FlatAppearance.MouseOverBackColor = UiColors.AccentHover;
            button.FlatAppearance.MouseDownBackColor = UiColors.AccentDown;
        }
        return button;
    }
}
