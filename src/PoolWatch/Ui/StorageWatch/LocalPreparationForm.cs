using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>A viewer for the tray's session. Disposing the window never disposes or restarts the work.</summary>
internal sealed partial class LocalPreparationForm : WizardWindow
{
    private readonly IPreparationSession _session;
    private readonly Func<string, string> _name;
    private readonly Func<string, string?>? _behaviour;
    private readonly Func<FeedbackBundle, string?>? _save;
    private readonly PreparationAnnouncements _announcements = new();
    private readonly System.Windows.Forms.Timer _refresh = new() { Interval = 250 };
    private readonly ToolTip _tips = new();
    private readonly int _uiThread = Environment.CurrentManagedThreadId;
    private SetupFonts _fonts = null!;
    private Panel _viewport = null!;
    private FlowLayoutPanel _footer = null!;
    private StorageColumn _body = null!;
    private bool _layingOut;
    private string? _lastView;
    private string? _detail;
    private Size? _beforeDetail;
    private readonly PreparationWindowSize _size;
    private bool _forceStart;
    private VerificationPrompt? _request;
    private VerificationReply? _reply;
    private FeedbackBundle? _feedback;
    private Guid? _displayedRun;

    public LocalPreparationForm(IPreparationSession session, Func<string, string>? name = null,
        Func<FeedbackBundle, string?>? save = null, PreparationWindowSize? size = null, float text = 1f,
        Func<string, string?>? behaviour = null) : base(text)
    {
        _session = session;
        _name = name ?? (id => id);
        _behaviour = behaviour;
        _save = save;
        _size = size ?? new();
        Text = "Storage Watch  ·  AI Dev Companion";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        RebuildView();
        _session.Changed += Updated;
        _refresh.Tick += (_, _) => Sync();
        ResizeEnd += (_, _) =>
        {
            if (WindowState == FormWindowState.Normal)
            {
                _size.Client = ClientSize;
                _beforeDetail = null;
            }
        };
    }

    private int S(int px) => WindowScale.S(px);

    protected override void BuildView()
    {
        SuspendLayout();
        foreach (Control control in Controls.Cast<Control>().ToArray()) control.Dispose();
        _fonts?.Dispose();
        _fonts = new SetupFonts(WindowScale);
        _viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, TabIndex = 0 };
        _footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true,
            Padding = new Padding(S(12), S(9), S(20), S(9)), BackColor = SetupTheme.Rail, TabIndex = 1
        };
        Controls.Add(_viewport);
        Controls.Add(_footer);
        _viewport.Resize += (_, _) => Arrange();
        ClientSize = PreferredClient;
        ResumeLayout(true);
        Sync(force: true);
    }

    protected override void OnFitted()
    {
        MinimumSize = Size;
        if (_size.Client is { } previous) ResizeInsideScreen(previous);
        Arrange();
    }

    private void ResizeInsideScreen(Size target)
    {
        if (WindowState != FormWindowState.Normal) return;
        Rectangle area = Visible || FittedArea.IsEmpty ? Screen.FromRectangle(Bounds).WorkingArea : FittedArea;
        Size frame = SizeFromClientSize(Size.Empty);
        var size = SetupWindowFit.Client(target, frame, area);
        ClientSize = size;
        Location = SetupWindowFit.Centre(Size, area, Bounds);
    }

    private void Updated()
    {
        if (_uiThread == Environment.CurrentManagedThreadId && !IsDisposed && !Disposing) Sync();
        // Worker changes are read by the UI timer. There is never one posted message per root.
    }

    private void Sync(bool force = false)
    {
        var state = _session.Snapshot;
        var run = state.Run;
        if (state.Working || state.Draining) _refresh.Start(); else _refresh.Stop();
        if (_displayedRun != run?.RunId)
        {
            _detail = null;
            _request = null;
            _reply = null;
            _feedback = null;
            _displayedRun = run?.RunId;
        }
        string status = PreparationProgress.Describe(state);
        string key = $"{_displayedRun} {status} {state.Working} {state.Draining} {_detail} {_forceStart}";
        if (!force && key == _lastView) return;
        _lastView = key;

        SuspendLayout();
        _tips.RemoveAll();
        foreach (Control c in _footer.Controls.Cast<Control>().ToArray()) c.Dispose();
        _body?.Dispose();
        _viewport.AutoScrollPosition = Point.Empty;
        _body = new StorageColumn(S(12)) { Padding = new Padding(S(32), S(20), S(32), S(24)) };
        _viewport.Controls.Add(_body);
        var header = new StorageRow(S(16), -S(146), 1);
        header.Controls.Add(new BrandBanner(S(146), lockup: true));
        header.Controls.Add(Line("Storage Watch    /    Local Preparation", _fonts.Bold, SetupTheme.Accent));
        _body.Controls.Add(header);
        if (state.Draining && run?.Finished != true)
        {
            Title("Finishing the current read");
            Add(status);
            Add("No new work will start while Windows finishes the last request. You can close this window.");
            if (run?.Status == PreparationStatus.Paused) ActionButton("Cancel", _session.Cancel);
            ActionButton("Close", Close);
        }
        else if (state.Problem != PreparationProblem.None && !_forceStart)
        {
            Title("Local Preparation");
            Add(status);
            if (state.Problem is not (PreparationProblem.Loading or PreparationProblem.Unavailable))
                ActionButton("Review and restart", ExplainAgain, true);
            ActionButton("Close", Close);
        }
        else if (state.Working || (!_forceStart && run?.Status is PreparationStatus.Running or PreparationStatus.Paused))
        {
            Progress(state, status);
        }
        else if (run is { Finished: true } && !_forceStart)
        {
            Report(run);
        }
        else
        {
            Title("See how your coding tools use this PC");
            Add("Start a one-time, read-only check. You can keep working with your coding apps open.");
            Feature(SetupIcon.Drive, "What we’ll look at",
                "First, local drives and signs of installed tools. Then temporary folders, repository and worktree markers, and caches in known locations.");
            Feature(SetupIcon.Lock, "What stays private",
                "The check uses the app’s administrator rights. It reads names and sizes, never file contents. It skips links and network drives. Results stay on this PC.");
            Feature(SetupIcon.Clock, "You stay in control",
                "We limit the work to one minute of active checks or two million entries. Gaps are shown. You can pause from the tray or close this window.");
            Add("Service Guard is unavailable for this check. No services will be paused or stopped.", _fonts.Small);
            if (_forceStart) Add("Starting again replaces your previous Local Preparation results.", _fonts.Bold);
            ActionButton(_forceStart ? "Start again" : "Start", () => { _forceStart = false; _ = _session.Start(); Sync(); }, true);
            if (_forceStart && run is { Finished: true })
                ActionButton("Back", () => { _forceStart = false; Sync(true); });
            else ActionButton("Later", () => { _session.Defer(); Close(); });
        }
        Arrange();
        ResumeLayout(true);
        if (_announcements.Changed(status, Environment.TickCount64, !state.Working))
        {
            _viewport.AccessibleName = status;
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }
    }

    private void ExplainAgain()
    {
        _detail = null;
        _forceStart = true;
        Sync(true);
    }

    private void Progress(PreparationSnapshot state, string description)
    {
        bool paused = state.Run?.Status == PreparationStatus.Paused;
        Title(paused ? "Local Preparation is paused" : "Local Preparation is running");
        Add(description, _fonts.Bold);
        _body.Controls.Add(new ProgressBar
        {
            AccessibleName = description, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = paused ? 0 : 35,
            MinimumSize = new(0, S(7)), Margin = new(0, S(8), 0, S(12))
        });
        Add("You can close this window and keep working. Progress stays on this PC.");
        Add("After a restart, work continues when AI Dev Companion next opens. If you pause it yourself, it waits for you.");
        if (state.Run?.Pause == PreparationPause.Pressure)
            Add("Saving your work and closing busy coding sessions can help. Nothing will be closed for you.");
        if (paused) ActionButton("Resume", () => { _ = _session.Resume(); Sync(); }, true);
        else ActionButton("Pause", _session.Pause, true);
        ActionButton("Cancel", _session.Cancel);
        ActionButton("Close", Close);
    }

    private void Feature(SetupIcon icon, string label, string text)
    {
        var row = new StorageRow(S(13), -S(23), 1) { Margin = new Padding(0, S(6), 0, 0) };
        var column = new StorageColumn(S(3));
        row.Controls.Add(new StorageGlyph(icon, S(21)) { AccessibleName = label });
        column.Controls.Add(Line(label, _fonts.Bold, SetupTheme.Ink));
        column.Controls.Add(Line(text, _fonts.Body, SetupTheme.Muted));
        row.Controls.Add(column);
        _body.Controls.Add(row);
    }

    private void Title(string text) => Add(text, _fonts.H1, SetupTheme.Ink);

    private static TextBlock Line(string text, Font font, Color color) => new()
    {
        Text = text, AccessibleName = text, Font = font, ForeColor = color, Margin = Padding.Empty
    };

    private void Add(string text, Font? font = null, Color? color = null) =>
        _body.Controls.Add(Line(text, font ?? _fonts.Body, color ?? SetupTheme.Muted));

    private SetupButton ButtonFor(string text, Action action, bool primary = false)
    {
        var button = new SetupButton(WindowScale, _fonts, text, primary) { AccessibleName = text, Margin = new Padding(S(4)) };
        button.Size = button.Needed;
        button.Click += (_, _) => action();
        return button;
    }

    private void ActionButton(string text, Action action, bool primary = false)
    {
        var button = ButtonFor(text, action, primary);
        _footer.Controls.Add(button);
    }

    private void Arrange()
    {
        if (_body is null || _layingOut || _viewport.IsDisposed) return;
        _layingOut = true;
        try
        {
            int width = Math.Max(1, _viewport.Width - SystemInformation.VerticalScrollBarWidth - S(2));
            int height = _body.Arrange(width);
            _body.Size = new(width, height);
            _viewport.AutoScrollMinSize = new Size(0, height);
        }
        finally { _layingOut = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _session.Changed -= Updated;
            _refresh.Dispose();
            _tips.Dispose();
            _fonts?.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class PreparationWindowSize
{
    public Size? Client { get; set; }
}
