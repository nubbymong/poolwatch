namespace PoolWatch.Ui.Setup;

/// <summary>Window sizing and keys shared by the setup wizards.</summary>
internal abstract class WizardWindow : Form
{
    protected WizardWindow(float textScale)
    {
        TextScale = textScale;
        Icon = TrayIcons.App;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = SetupTheme.Window;
    }

    protected float TextScale { get; }
    protected SetupScale WindowScale { get; private set; }
    protected Size PreferredClient => new(WindowScale.S(SetupWindowFit.Design.Width), WindowScale.S(SetupWindowFit.Design.Height));

    protected void RebuildView()
    {
        WindowScale = SetupScale.For(this, TextScale);
        BuildView();
    }

    protected abstract void BuildView();

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var over = Owner?.Bounds;
        var area = SetupWindowFit.Area(over, Cursor.Position, r => Screen.FromRectangle(r).WorkingArea, p => Screen.FromPoint(p).WorkingArea);
        FitTo(area, over);
    }

    internal void FitTo(Rectangle area, Rectangle? over = null)
    {
        // Drop the previous display's lower bound before measuring a resizable window again.
        if (FormBorderStyle == FormBorderStyle.Sizable) MinimumSize = Size.Empty;
        FittedArea = area;
        // WinForms can retain the requested client size after clamping the outer window.
        var frame = SizeFromClientSize(Size.Empty);
        ClientSize = SetupWindowFit.Client(PreferredClient, frame, area);
        if (Width > area.Width || Height > area.Height)
            Size = new Size(Math.Max(1, Math.Min(Width, area.Width)), Math.Max(1, Math.Min(Height, area.Height)));
        Location = SetupWindowFit.Centre(Size, area, over);
        OnFitted();
    }

    protected Rectangle FittedArea { get; private set; }
    protected virtual void OnFitted() { }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RebuildView();
        FitTo(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea, e.SuggestedRectangle);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        const int keyDown = 0x100;
        const long keyWasDown = 1L << 30;
        // A held Enter must not activate the focused control or advance more than one step.
        if (msg.Msg == keyDown && (keyData & Keys.KeyCode) == Keys.Enter && ((long)msg.LParam & keyWasDown) != 0)
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        Close();
        return true;
    }
}
