namespace PoolWatch.Ui;

/// <summary>Serialises requests on the UI thread, including a second click during window creation.</summary>
internal sealed class OpeningFeedback
{
    private bool _opening;

    public void Open(bool needsFeedback, Func<IDisposable?> show, Action open)
    {
        if (_opening) return;
        _opening = true;
        try
        {
            using var notice = needsFeedback ? show() : null;
            open();
        }
        finally
        {
            _opening = false;
        }
    }
}

/// <summary>A single paint while the existing UI thread builds the window. Nothing runs while the app is idle.</summary>
internal sealed class OpeningNotice : Form
{
    internal const string Message = "Opening AI Dev Companion…";

    public static bool ForStartup(bool tray, bool smoke) => !tray && !smoke;

    public static OpeningNotice? TryShow(Action<string> log)
    {
        OpeningNotice? notice = null;
        try
        {
            notice = new OpeningNotice();
            notice.Show();
            notice.Update(); // Paint now, before building the main window. Do not run a nested message loop.
            return notice;
        }
        catch (Exception ex)
        {
            notice?.Dispose();
            log("The opening indicator was unavailable: " + ex.GetType().Name);
            return null;
        }
    }

    private OpeningNotice()
    {
        Text = AccessibleName = Message;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(31, 28, 44);
        ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.White;
        var text = TextRenderer.MeasureText(Message, Font);
        ClientSize = new Size(text.Width + 92, Math.Max(76, text.Height + 32));
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int pad = LogicalToDeviceUnits(18), size = LogicalToDeviceUnits(40);
        e.Graphics.DrawIcon(TrayIcons.App, new Rectangle(pad, (ClientSize.Height - size) / 2, size, size));
        int left = pad + size + LogicalToDeviceUnits(12);
        TextRenderer.DrawText(e.Graphics, Message, Font, new Rectangle(left, 0, ClientSize.Width - left - pad, ClientSize.Height),
            ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle,
            SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(128, 108, 168), ButtonBorderStyle.Solid);
    }
}
