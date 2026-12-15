using System.Runtime.InteropServices;
using PoolWatch.Core.Storage;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>The one-time Storage Watch walkthrough and its saved, read-only baseline.</summary>
internal sealed class StorageWatchForm : WizardWindow
{
    private readonly StorageWizardSession _session;
    private readonly Func<bool> _confirmStartAgain;
    private readonly Func<string, bool> _confirmDiscard;
    private SetupFonts? _fonts;
    private StorageWatchPages _pages = null!;
    private Panel _frame = null!, _viewport = null!, _rail = null!, _footer = null!;
    private StorageColumn _railContent = null!;
    private TextBlock _status = null!;
    private SetupButton _back = null!, _secondary = null!, _next = null!;
    private Control? _railCurrent;
    private StorageWatchPages.Page? _page;
    private StorageStep? _shownStep;
    private bool _shownFindings, _shownRecovery, _shownRecoveryRestart, _settingAgent, _arranging;
    private string _draftRequest = "", _draftResponse = "";
    private bool _closingApproved;

    public StorageWatchForm(StorageWizardSession session, float text = 1f,
        Func<bool>? confirmStartAgain = null, Func<string, bool>? confirmDiscard = null) : base(text)
    {
        _session = session;
        _confirmStartAgain = confirmStartAgain ?? ConfirmStartAgain;
        _confirmDiscard = confirmDiscard ?? ConfirmDiscard;
        _session.ConfirmDiscard = _confirmDiscard;
        AutoScaleMode = AutoScaleMode.None;
        RebuildView();
        session.Changed += Sync;
    }

    protected override void BuildView()
    {
        var old = _frame;
        var oldFonts = _fonts;
        var scale = WindowScale;
        var fonts = _fonts = new SetupFonts(scale);
        _pages = new StorageWatchPages(scale, fonts);
        _frame = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _viewport = new Panel { AutoScroll = true, TabIndex = 0, BackColor = SetupTheme.Window };
        _rail = new Panel { AutoScroll = true, BackColor = SetupTheme.Rail, AccessibleName = "Storage Watch progress", TabStop = false };
        _footer = new Panel { TabIndex = 1, BackColor = SetupTheme.Window };
        _footer.Paint += (_, e) =>
        {
            using var line = new Pen(SetupTheme.Line);
            e.Graphics.DrawLine(line, 0, 0, _footer.Width, 0);
        };
        _status = new TextBlock { Font = fonts.Small, AccessibleRole = AccessibleRole.Alert };
        _back = new SetupButton(scale, fonts, "Back", primary: false);
        _secondary = new SetupButton(scale, fonts, "Save for later", primary: false, small: true);
        _next = new SetupButton(scale, fonts, "Next", primary: true);
        _back.Click += (_, _) =>
        {
            if (_session.CanBack && MayLeaveDraft()) _session.Back();
        };
        _secondary.Click += (_, _) =>
        {
            if (_session.CanStartAgain) _session.StartAgain(_confirmStartAgain);
            else RequestClose();
        };
        _next.Click += async (_, _) =>
        {
            if (CloseOnly) RequestClose();
            else await _session.NextAsync(_draftResponse);
        };
        _footer.Controls.AddRange([_status, _back, _secondary, _next]);
        _frame.Controls.AddRange([_viewport, _footer, _rail]);
        _frame.Resize += (_, _) => Arrange();
        _page = null;
        _shownStep = null;
        _railContent = null!;
        SuspendLayout();
        if (old is not null) Controls.Remove(old);
        Controls.Add(_frame);
        AcceptButton = _next;
        ClientSize = PreferredClient;
        Sync();
        ResumeLayout(true);
        old?.Dispose();
        oldFonts?.Dispose();
    }

    private void Sync()
    {
        var state = _session.State;
        bool recovery = SetupBlocked;
        bool recoveryRestart = recovery && _session.CanStartAgain;
        bool pageChanged = _shownStep != state.Step || _shownRecovery != recovery || _shownRecoveryRestart != recoveryRestart;
        bool hasFindings = state.Findings.Length > 0;
        if (_draftRequest != state.RequestId || pageChanged && state.Step != StorageStep.AgentCheck)
        {
            _draftRequest = state.RequestId;
            _draftResponse = "";
        }
        if (pageChanged || (state.Step == StorageStep.AgentCheck && _shownFindings != hasFindings))
        {
            if (_page is { } old) { _viewport.Controls.Remove(old.Content); old.Content.Dispose(); }
            _shownStep = state.Step;
            _shownFindings = hasFindings;
            _shownRecovery = recovery;
            _shownRecoveryRestart = recoveryRestart;
            _page = _pages.Build(_session, ShowPreview, ShowCurrentFindings, EditAgent);
            _viewport.AccessibleName = _page.Heading.Text;
            _viewport.Controls.Add(_page.Content);
            _viewport.AutoScrollPosition = Point.Empty;
            if (_page.Agent is { } fields)
            {
                fields.Response.Text = _draftResponse;
                fields.Response.TextChanged += (_, _) =>
                {
                    _draftResponse = fields.Response.Text;
                    UpdateAdvance();
                };
            }
            BuildRail(state.Step);
            Text = CloseOnly ? "Storage Watch" : "Set up AI Dev Companion";
        }

        if (_page?.Agent is { } agent)
        {
            _settingAgent = true;
            try
            {
                StorageWatchPages.SyncAgentChoices(agent.Choice, state);
                bool missingRecommendation = state.Agent != AgentChoice.None && StorageReview.Recommendation(state, state.Agent) is null;
                agent.Consent.Enabled = _session.CanConsent;
                agent.Consent.Visible = !missingRecommendation;
                agent.Consent.Checked = state.PlanConfirmed;
                agent.Preview.Enabled = _session.CanPreview;
                bool readyForResponse = _session.CanAdvance;
                agent.Response.Enabled = readyForResponse;
                agent.ResponseHelp.Text = missingRecommendation
                    ? "No model is recommended for this agent. Choose another agent or use local results."
                    : readyForResponse ? "Paste the original answer here." : "Preview the request to enable the response box.";
                if (agent.Response.Text != _draftResponse) agent.Response.Text = _draftResponse;
            }
            finally { _settingAgent = false; }
        }
        if (_page?.CheckAgain is { } retry) retry.Enabled = _session.CanCheckAgain;
        if (_page?.AgentReview is { } review) review.Enabled = _session.CanOpenAgentReview;

        _back.Visible = ShowBack;
        _back.Enabled = _session.CanBack;
        _secondary.Visible = ShowSecondary;
        _secondary.Text = _session.CanStartAgain ? "Start again" :
            state.Step <= StorageStep.Invitation ? "Set up later" : "Save for later";
        _next.Text = CloseOnly ? "Close" : state.Step switch
        {
            StorageStep.Welcome => "Set up",
            StorageStep.InstalledApps when state.Findings.Length > 0 => "Confirm local results",
            StorageStep.InstalledApps or StorageStep.Review => "Confirm",
            StorageStep.AgentCheck => "Review results",
            _ => "Next",
        };
        _status.Text = _session.Busy ? "Reading existing records…" : _session.Error;
        _status.ForeColor = _session.Error.Length > 0 ? SetupTheme.Error : SetupTheme.Muted;
        _status.Visible = _status.Text.Length > 0;
        UpdateAdvance();
        Arrange();
        if (pageChanged && Visible)
        {
            _page?.Heading.Focus();
            if (_railCurrent is { } row) _rail.ScrollControlIntoView(row);
        }
    }

    private bool SetupBlocked => _session.AccountUnavailable || _session.LoadFailed;
    private bool CloseOnly => SetupBlocked || _session.State.Step == StorageStep.Confirmed;
    private bool ShowBack => !CloseOnly && _session.Visits.Length > 0;
    private bool ShowSecondary => !CloseOnly || _session.CanStartAgain;

    private bool ConfirmStartAgain() => MessageBox.Show(this,
        "Start a new Storage Watch setup? Your current saved setup will replace any earlier backup.", "Start again",
        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private bool ConfirmDiscard(string question)
    {
        using var window = DiscardWindow(question);
        return window.ShowDialog(this) == DialogResult.Yes;
    }

    internal Form DiscardWindow(string question)
    {
        var window = Auxiliary("Agent answer", out var actions);
        var keep = (Button)window.CancelButton!;
        keep.Text = "Keep answer";
        window.AcceptButton = keep;
        actions.Controls.Add(new Button { Text = "Discard answer", DialogResult = DialogResult.Yes, AutoSize = true });
        var message = new Label
        {
            Text = question, Dock = DockStyle.Top, AutoSize = true,
            MaximumSize = new Size(Math.Max(1, window.ClientSize.Width - window.Padding.Horizontal), 0),
        };
        window.Controls.Add(message);
        window.ClientSize = new Size(window.ClientSize.Width,
            message.PreferredSize.Height + actions.PreferredSize.Height + window.Padding.Vertical + WindowScale.S(16));
        window.ActiveControl = keep;
        return window;
    }

    private bool MayLeaveDraft() => string.IsNullOrWhiteSpace(_draftResponse) ||
        _confirmDiscard("This answer is still in the response box. Leaving will discard the draft. Keep it or discard it?");

    private void EditAgent(Action edit)
    {
        if (_settingAgent) return;
        if (MayLeaveDraft()) edit();
        else Sync();
    }

    private void UpdateAdvance() => _next.Enabled = CloseOnly ||
        (_session.CanAdvance && (!_session.NeedsResponse || !string.IsNullOrWhiteSpace(_draftResponse)));

    private void BuildRail(StorageStep step)
    {
        var fonts = _fonts!;
        var scale = WindowScale;
        if (_railContent is not null) { _rail.Controls.Remove(_railContent); _railContent.Dispose(); }
        _railContent = new StorageColumn(0);
        _railContent.Controls.Add(new BrandBanner(scale.S(200)) { Font = fonts.Brand, Margin = Padding.Empty });
        var steps = new StorageColumn(scale.S(4))
        {
            Margin = Padding.Empty, Padding = new Padding(scale.S(14), scale.S(20), scale.S(14), scale.S(10)),
        };
        _railCurrent = null;
        if (SetupBlocked)
            Add("Storage Watch", active: false);
        else if (step < StorageStep.Invitation)
        {
            Add("Welcome", step == StorageStep.Welcome);
            if (step != StorageStep.Welcome)
                Add(StepLabel(step), active: true);
        }
        else
        {
            Add("Storage Watch setup", step == StorageStep.Invitation);
            Add("Environment", step is StorageStep.Environment or StorageStep.EnvironmentFacts);
            Add("Installed apps", step is StorageStep.FindApps or StorageStep.InstalledApps);
            if (step is StorageStep.AgentCheck or StorageStep.Review || step == StorageStep.Confirmed && _session.State.PlanConfirmed)
                Add("Review by copy and paste", step == StorageStep.AgentCheck);
            if (step == StorageStep.Review)
                Add("Review results", active: true);
            Add(step == StorageStep.Confirmed ? "Setup confirmed" : "Confirm", step == StorageStep.Confirmed);
        }
        _railContent.Controls.Add(steps);
        _rail.Controls.Add(_railContent);
        _rail.AutoScrollPosition = Point.Empty;
        return;

        void Add(string text, bool active)
        {
            var row = new StorageColumn(0)
            {
                BackColor = active ? SetupTheme.AccentSoft : SetupTheme.Rail,
                Padding = new Padding(scale.S(9), scale.S(6), scale.S(7), scale.S(6)),
                Margin = Padding.Empty,
            };
            row.Controls.Add(new TextBlock
            {
                Text = text, ForeColor = active ? SetupTheme.Accent : SetupTheme.Muted,
                Font = active ? fonts.RailNow : fonts.Rail, Margin = Padding.Empty,
                AccessibleDescription = active ? $"Current step. {StepLabel(step)}" : "",
            });
            steps.Controls.Add(row);
            if (active) _railCurrent = row;
        }
    }

    private static string StepLabel(StorageStep step) => step switch
    {
        StorageStep.Purpose => "Our purpose",
        StorageStep.DriveProblem => "The problem",
        StorageStep.DriveActivity => "Drive activity",
        StorageStep.Causes => "Cleanup risks",
        StorageStep.Overview => "App overview",
        StorageStep.Invitation => "Storage Watch setup",
        StorageStep.Environment => "Check drives and Linux",
        StorageStep.EnvironmentFacts => "Drive and Linux results",
        StorageStep.FindApps => "Check coding apps",
        StorageStep.InstalledApps => "Installed app results",
        StorageStep.AgentCheck => "Review by copy and paste",
        StorageStep.Review => "Review results",
        StorageStep.Confirmed => "Setup confirmed",
        _ => "Welcome",
    };

    private void Arrange()
    {
        if (_arranging || _page is null || _frame.Width < 1 || _frame.Height < 1) return;
        _arranging = true;
        try
        {
            int railWidth = Math.Min(WindowScale.S(200), _frame.Width / 3);
            int mainWidth = _frame.Width - railWidth;
            int footerHeight = ArrangeFooter(mainWidth);
            _rail.SetBounds(0, 0, railWidth, _frame.Height);
            _footer.SetBounds(railWidth, _frame.Height - footerHeight, mainWidth, footerHeight);
            _viewport.SetBounds(railWidth, 0, mainWidth, Math.Max(0, _frame.Height - footerHeight));
            ArrangeScroll(_viewport, _page.Content);
            ArrangeScroll(_rail, _railContent);
        }
        finally { _arranging = false; }
    }

    private int ArrangeFooter(int width)
    {
        bool showBack = ShowBack;
        var scale = WindowScale;
        var (pad, gap) = (Math.Min(scale.S(24), width / 12), scale.S(10));
        int room = Math.Max(1, width - 2 * pad);
        int y = scale.S(14);
        if (_status.Text.Length > 0)
        {
            int height = _status.Measure(room);
            _status.SetBounds(pad, y, room, height);
            y += height + gap;
        }
        int nextWidth = Math.Min(room, _next.Needed.Width), backWidth = Math.Min(room, _back.Needed.Width);
        int secondaryWidth = Math.Min(room, _secondary.Needed.Width);
        int navHeight = Math.Max(_next.Needed.Height, showBack ? _back.Needed.Height : 0);
        int navWidth = nextWidth + (showBack ? backWidth + gap : 0);
        if (ShowSecondary)
        {
            if (secondaryWidth + gap + navWidth > room)
            {
                _secondary.SetBounds(pad, y, secondaryWidth, _secondary.Needed.Height);
                y += _secondary.Height + gap;
            }
            else
                _secondary.SetBounds(pad, y + (navHeight - _secondary.Needed.Height) / 2, secondaryWidth, _secondary.Needed.Height);
        }
        if (showBack && navWidth > room)
        {
            _back.SetBounds(width - pad - backWidth, y, backWidth, _back.Needed.Height);
            y += _back.Height + gap;
        }
        else if (showBack)
            _back.SetBounds(width - pad - nextWidth - gap - backWidth, y, backWidth, _back.Needed.Height);
        _next.SetBounds(width - pad - nextWidth, y, nextWidth, _next.Needed.Height);
        return Math.Max(scale.S(62), y + navHeight + scale.S(14) + 1);
    }

    private void ArrangeScroll(Panel viewport, StorageColumn content)
    {
        int width = Math.Max(1, viewport.Width);
        int height = content.Arrange(width);
        if (height > viewport.Height)
        {
            width = Math.Max(1, width - WindowScale.ScrollBarWidth);
            height = content.Arrange(width);
        }
        content.SetBounds(0, viewport.AutoScrollPosition.Y, width, height);
    }

    protected override void OnFitted() => Arrange();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _page?.Heading.Focus();
        if (_railCurrent is { } row) _rail.ScrollControlIntoView(row);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.PageDown or Keys.PageUp && _page is { } page &&
            page.Content.Height > _viewport.ClientSize.Height && !EditorHasFocus(page.Content))
        {
            int height = _viewport.ClientSize.Height;
            int next = -_viewport.AutoScrollPosition.Y + (keyData == Keys.PageDown ? height : -height);
            _viewport.AutoScrollPosition = new Point(0, Math.Clamp(next, 0, page.Content.Height - height));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static bool EditorHasFocus(Control control) => control is TextBoxBase or ComboBox or DataGridView
        ? control.ContainsFocus
        : control.Controls.Cast<Control>().Any(EditorHasFocus);

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        RequestClose();
        return true;
    }

    private void RequestClose()
    {
        if (!MayLeaveDraft() || !_session.SaveForLater()) return;
        _closingApproved = true;
        try { Close(); }
        finally { _closingApproved = false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && !_closingApproved && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = !MayLeaveDraft() || !_session.SaveForLater();
    }

    private void ShowPreview()
    {
        using var preview = PreviewWindow();
        if (preview is null) return;
        preview.ShowDialog(this);
        _page?.Agent?.Response.Focus();
    }

    internal Form? PreviewWindow()
    {
        string prompt = _session.PreviewPrompt();
        if (prompt.Length == 0) return null;
        string requestId = _session.State.RequestId;
        bool previouslyPreviewed = _session.State.PreviewedRequestId == requestId;
        var window = Auxiliary("Proposed agent request", out var actions);
        window.Shown += (_, _) => _session.RequestPreviewShown(requestId);
        var request = new TextBox
        {
            Text = prompt.ReplaceLineEndings(Environment.NewLine), AccessibleName = "Exact proposed agent request",
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Dock = DockStyle.Fill,
            BackColor = SetupTheme.Window, ForeColor = SetupTheme.Ink,
        };
        var help = new Label
        {
            Text = "Storage Watch does not connect to your agent. " + (previouslyPreviewed
                ? "If you already sent this request, paste the original answer. Otherwise use a fresh agent session without file access or commands."
                : "Paste this request into a fresh agent session without file access or commands."),
            AutoSize = false, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, WindowScale.S(8)),
        };
        void FitInstructions() =>
            help.Height = help.GetPreferredSize(new Size(window.ClientSize.Width - window.Padding.Horizontal, 0)).Height;
        help.TextChanged += (_, _) => FitInstructions();
        window.ClientSizeChanged += (_, _) => FitInstructions();
        FitInstructions();
        var copy = new Button { Text = "Copy request", AutoSize = true };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(prompt);
                help.Text = previouslyPreviewed
                    ? "Request copied. If you already sent it, paste the original answer in Storage Watch."
                    : "Request copied. Send it in your chosen agent and bring its response back here.";
            }
            catch (ExternalException)
            {
                help.Text = "The clipboard is busy. Try again or select and copy the request yourself.";
            }
        };
        actions.Controls.Add(copy);
        window.Controls.Add(request);
        request.BringToFront();
        window.Controls.Add(help);
        help.SendToBack();
        return window;
    }

    private void ShowCurrentFindings()
    {
        var state = _session.State;
        using var window = Auxiliary("Storage Watch evidence", out _);
        var area = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var content = new StorageColumn(WindowScale.S(12));
        content.Controls.Add(_pages.CurrentFindings(state));
        if (state.SupersededReview is { } previous)
        {
            string reason = previous.Reason switch
            {
                StorageReviewChange.UsageChanged => "An answer in the earlier setup changed.",
                StorageReviewChange.EnvironmentRechecked => "A new drive and Linux check changed the results.",
                _ => "A new coding app check changed the results.",
            };
            content.Controls.Add(new TextBlock { Font = _fonts!.Bold, Text = "Earlier agent answer" });
            content.Controls.Add(new TextBlock { Font = _fonts!.Body, Text = reason + " Setup uses the current results." });
            content.Controls.Add(_pages.CurrentFindings(new StorageBaseline
            {
                Inventory = previous.Inventory, PlanConfirmed = true, Findings = previous.Findings,
            }));
        }
        area.Controls.Add(content);
        area.Resize += (_, _) => ArrangeScroll(area, content);
        window.Controls.Add(area);
        area.BringToFront();
        window.ShowDialog(this);
    }

    private Form Auxiliary(string title, out FlowLayoutPanel actions)
    {
        var window = new Form
        {
            Text = title, Icon = Icon, Font = _fonts!.Body, BackColor = SetupTheme.Window, StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.None, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(Math.Min(ClientSize.Width, WindowScale.S(630)), Math.Min(ClientSize.Height, WindowScale.S(468))),
            Padding = new Padding(WindowScale.S(12)),
        };
        actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
        actions.Controls.Add(close);
        window.Controls.Add(actions);
        window.CancelButton = close;
        return window;
    }

    internal List<string> LayoutProblems(Func<Control, bool>? shown = null)
    {
        shown ??= control => control.Visible;
        Arrange();
        var problems = new List<string>();
        MainForm.ClippedControls(this, problems, shown);
        StorageLayout.CheckText(this, problems, shown);
        if (_viewport.HorizontalScroll.Visible || _rail.HorizontalScroll.Visible) problems.Add("The wizard scrolls sideways.");
        return problems;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _draftResponse = "";
            _session.ConfirmDiscard = null;
            _session.Changed -= Sync;
            _session.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _fonts?.Dispose();
    }
}
