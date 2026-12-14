using System.Runtime.InteropServices;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>The one-time Storage Watch walkthrough and its saved, read-only baseline.</summary>
internal sealed class StorageWatchForm : Form
{
    private readonly StorageWizardSession _session;
    private readonly IStorageCatalogueUpdates? _updates;
    private readonly CancellationTokenSource _close = new();
    private readonly float _text;
    private SetupScale _scale;
    private SetupFonts? _fonts;
    private StorageWatchPages _pages = null!;
    private Panel _frame = null!, _viewport = null!, _rail = null!, _footer = null!;
    private StorageColumn _railContent = null!;
    private TextBlock _status = null!;
    private TextBlock _knowledgeStatus = null!;
    private SetupButton _back = null!, _later = null!, _next = null!;
    private SetupButton _checkKnowledge = null!;
    private StorageWatchPages.Page? _page;
    private StorageStep? _shownStep;
    private bool _shownFindings, _settingAgent, _arranging;
    private string _draftRequest = "", _draftResponse = "";
    private string? _knowledgeRevision;
    private string _knowledgeFeedback = "";
    private bool _checkingKnowledge;

    public StorageWatchForm(StorageWizardSession session, float text = 1f, IStorageCatalogueUpdates? updates = null)
    {
        _session = session;
        _updates = updates;
        _knowledgeRevision = updates?.CurrentRevision(_close.Token);
        _text = text;
        Icon = TrayIcons.App;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = SetupTheme.Window;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        Build();
        session.Changed += Sync;
    }

    private Size Preferred => new(_scale.S(SetupWindowFit.Design.Width), _scale.S(SetupWindowFit.Design.Height));

    private void Build()
    {
        var old = _frame;
        var oldFonts = _fonts;
        _scale = SetupScale.For(this, _text);
        var fonts = _fonts = new SetupFonts(_scale);
        _pages = new StorageWatchPages(_scale, fonts);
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
        _knowledgeStatus = new TextBlock { Font = fonts.Small, ForeColor = SetupTheme.Muted, AccessibleRole = AccessibleRole.Alert };
        _checkKnowledge = new SetupButton(_scale, fonts, "Check for knowledge updates", primary: false, small: true);
        _checkKnowledge.Click += async (_, _) => await CheckKnowledge();
        _back = new SetupButton(_scale, fonts, "Back", primary: false);
        _later = new SetupButton(_scale, fonts, "Save for later", primary: false, small: true);
        _next = new SetupButton(_scale, fonts, "Next", primary: true);
        _back.Click += (_, _) => _session.Back();
        _later.Click += (_, _) => { if (_session.SaveForLater()) Close(); };
        _next.Click += async (_, _) =>
        {
            if (_session.State.Step == StorageStep.Confirmed) Close();
            else await _session.NextAsync(_draftResponse);
        };
        _footer.Controls.AddRange([_knowledgeStatus, _checkKnowledge, _status, _back, _later, _next]);
        _frame.Controls.AddRange([_viewport, _footer, _rail]);
        _frame.Resize += (_, _) => Arrange();
        _page = null;
        _shownStep = null;
        _railContent = null!;
        SuspendLayout();
        if (old is not null) Controls.Remove(old);
        Controls.Add(_frame);
        AcceptButton = _next;
        ClientSize = Preferred;
        Sync();
        ResumeLayout(true);
        old?.Dispose();
        oldFonts?.Dispose();
    }

    private void Sync()
    {
        var state = _session.State;
        bool pageChanged = _shownStep != state.Step;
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
            Text = state.Step == StorageStep.Confirmed ? "Storage Watch" : "Set up AI Dev Companion";
        }

        if (_page?.Agent is { } agent)
        {
            _settingAgent = true;
            try
            {
                for (int i = 0; i < agent.Choice.Items.Count; i++)
                {
                    if (StorageWatchPages.Choice(agent.Choice.Items[i]) != state.Agent) continue;
                    agent.Choice.SelectedIndex = i;
                    break;
                }
                agent.Consent.Enabled = state.Agent != AgentChoice.None;
                agent.Consent.Checked = state.PlanConfirmed;
                agent.Preview.Enabled = _session.CanPreview;
                bool readyForResponse = _session.CanAdvance;
                agent.Response.Enabled = readyForResponse;
                agent.ResponseHelp.Text = readyForResponse
                    ? "Already sent this request? Paste the original answer here. You don’t need to send it again."
                    : "Preview the request first. You can save your progress and return with the answer later.";
                if (agent.Response.Text != _draftResponse) agent.Response.Text = _draftResponse;
            }
            finally { _settingAgent = false; }
        }
        if (_page?.CheckAgain is { } retry) retry.Enabled = _session.CanCheckAgain;

        _back.Visible = state.Step is not (StorageStep.Welcome or StorageStep.Confirmed);
        _back.Enabled = _session.CanBack;
        _later.Visible = (int)state.Step >= (int)StorageStep.Invitation && state.Step != StorageStep.Confirmed;
        _later.Text = state.Step == StorageStep.Invitation ? "Set up later" : "Save for later";
        _next.Text = state.Step switch
        {
            StorageStep.Review => "Confirm baseline",
            StorageStep.Confirmed => "Close",
            _ => "Next",
        };
        _status.Text = _session.Busy ? "Reading existing records…" : _session.Error;
        _status.ForeColor = _session.Error.Length > 0 ? SetupTheme.Error : SetupTheme.Muted;
        _status.Visible = _status.Text.Length > 0;
        SyncKnowledge();
        UpdateAdvance();
        Arrange();
        if (pageChanged && Visible) _page?.Heading.Focus();
    }

    private bool ShowKnowledge => _updates is not null && (int)_session.State.Step >= (int)StorageStep.Invitation;

    private void SyncKnowledge()
    {
        _checkKnowledge.Visible = _knowledgeStatus.Visible = ShowKnowledge;
        _checkKnowledge.Enabled = !_checkingKnowledge;
        if (!ShowKnowledge) return;
        string version = _knowledgeRevision is { } revision ? $"Storage knowledge {revision}." : "Storage knowledge unavailable.";
        _knowledgeStatus.Text = $"{version} Checks contact GitHub and send no PC data." +
            (_knowledgeFeedback.Length == 0 ? "" : " " + _knowledgeFeedback);
    }

    private async Task CheckKnowledge()
    {
        if (!ShowKnowledge || _updates is not { } updates || _checkingKnowledge) return;
        _checkingKnowledge = true;
        _knowledgeFeedback = "Checking for updates…";
        SyncKnowledge();
        Arrange();

        var stop = _close.Token;
        var result = await Task.Run(() => updates.CheckAsync(stop));
        if (IsDisposed || Disposing) return;
        _checkingKnowledge = false;
        _knowledgeRevision = result.Revision ?? _knowledgeRevision;
        _knowledgeFeedback = result.Outcome switch
        {
            StorageCatalogueUpdateOutcome.Installed => "Updated for new checks. Existing results are kept.",
            StorageCatalogueUpdateOutcome.Current => "No newer knowledge is published.",
            _ => "Couldn’t load a verified update.",
        };
        SyncKnowledge();
        Arrange();
    }

    private void EditAgent(Action edit)
    {
        if (!_settingAgent) edit();
    }

    private void UpdateAdvance() => _next.Enabled = _session.State.Step == StorageStep.Confirmed ||
        (_session.CanAdvance && (!_session.NeedsResponse || !string.IsNullOrWhiteSpace(_draftResponse)));

    private void BuildRail(StorageStep step)
    {
        var fonts = _fonts!;
        if (_railContent is not null) { _rail.Controls.Remove(_railContent); _railContent.Dispose(); }
        _railContent = new StorageColumn(0);
        _railContent.Controls.Add(new BrandBanner(_scale.S(200)) { Font = fonts.Brand, Margin = Padding.Empty });
        var steps = new StorageColumn(_scale.S(4))
        {
            Margin = Padding.Empty, Padding = new Padding(_scale.S(14), _scale.S(20), _scale.S(14), _scale.S(10)),
        };
        if ((int)step <= (int)StorageStep.Invitation)
        {
            Add("Welcome", step == StorageStep.Welcome);
            Add("Our purpose", step == StorageStep.Purpose);
            bool whatsNew = step is StorageStep.Memory or StorageStep.Drives or StorageStep.Causes or StorageStep.Overview;
            Add("What’s new", whatsNew);
            if (whatsNew)
            {
                Add("The problem", step == StorageStep.Memory, inset: true);
                Add("Drive activity", step == StorageStep.Drives, inset: true);
                Add("Cleanup risks", step == StorageStep.Causes, inset: true);
                Add("App overview", step == StorageStep.Overview, inset: true);
            }
            Add("Storage Watch", step == StorageStep.Invitation);
        }
        else
        {
            Add(step == StorageStep.Confirmed ? "Storage Watch" : "Storage Watch setup", active: false, heading: true);
            Add("Environment", step == StorageStep.Environment);
            Add("Drives and file systems", step == StorageStep.EnvironmentFacts);
            Add("Installed apps", step is StorageStep.FindApps or StorageStep.InstalledApps);
            Add("Current use", step == StorageStep.CurrentUse);
            Add("Agent review", step is StorageStep.AgentCheck or StorageStep.Review or StorageStep.Confirmed);
        }
        _railContent.Controls.Add(steps);
        _rail.Controls.Add(_railContent);
        _rail.AutoScrollPosition = Point.Empty;
        return;

        void Add(string text, bool active, bool inset = false, bool heading = false)
        {
            var row = new StorageColumn(0)
            {
                BackColor = active ? SetupTheme.AccentSoft : SetupTheme.Rail,
                Padding = new Padding(_scale.S(inset ? 21 : 9), _scale.S(6), _scale.S(7), _scale.S(6)),
                Margin = Padding.Empty,
            };
            row.Controls.Add(new TextBlock
            {
                Text = text, ForeColor = active || heading ? SetupTheme.Accent : SetupTheme.Muted,
                Font = active || heading ? fonts.RailNow : fonts.Rail, Margin = Padding.Empty,
                AccessibleDescription = active ? "Current step" : "",
            });
            steps.Controls.Add(row);
        }
    }

    private void Arrange()
    {
        if (_arranging || _page is null || _frame.Width < 1 || _frame.Height < 1) return;
        _arranging = true;
        try
        {
            int railWidth = Math.Min(_scale.S(200), _frame.Width / 3);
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
        var step = _session.State.Step;
        bool showBack = step is not (StorageStep.Welcome or StorageStep.Confirmed);
        bool showLater = (int)step >= (int)StorageStep.Invitation && step != StorageStep.Confirmed;
        var (pad, gap) = (Math.Min(_scale.S(24), width / 12), _scale.S(10));
        int room = Math.Max(1, width - 2 * pad);
        int y = _scale.S(14);
        if (_status.Text.Length > 0)
        {
            int height = _status.Measure(room);
            _status.SetBounds(pad, y, room, height);
            y += height + gap;
        }
        if (ShowKnowledge)
        {
            int height = _knowledgeStatus.Measure(room);
            _knowledgeStatus.SetBounds(pad, y, room, height);
            y += height + gap;
            var button = _checkKnowledge.Needed;
            _checkKnowledge.SetBounds(pad, y, Math.Min(room, button.Width), button.Height);
            y += button.Height + gap;
        }
        int nextWidth = Math.Min(room, _next.Needed.Width), backWidth = Math.Min(room, _back.Needed.Width);
        int laterWidth = Math.Min(room, _later.Needed.Width);
        int navHeight = Math.Max(_next.Needed.Height, showBack ? _back.Needed.Height : 0);
        int navWidth = nextWidth + (showBack ? backWidth + gap : 0);
        if (showLater)
        {
            if (laterWidth + gap + navWidth > room)
            {
                _later.SetBounds(pad, y, laterWidth, _later.Needed.Height);
                y += _later.Height + gap;
            }
            else
                _later.SetBounds(pad, y + (navHeight - _later.Needed.Height) / 2, laterWidth, _later.Needed.Height);
        }
        if (showBack && navWidth > room)
        {
            _back.SetBounds(width - pad - backWidth, y, backWidth, _back.Needed.Height);
            y += _back.Height + gap;
        }
        else if (showBack)
            _back.SetBounds(width - pad - nextWidth - gap - backWidth, y, backWidth, _back.Needed.Height);
        _next.SetBounds(width - pad - nextWidth, y, nextWidth, _next.Needed.Height);
        return Math.Max(_scale.S(62), y + navHeight + _scale.S(14) + 1);
    }

    private void ArrangeScroll(Panel viewport, StorageColumn content)
    {
        int width = Math.Max(1, viewport.Width);
        int height = content.Arrange(width);
        if (height > viewport.Height)
        {
            width = Math.Max(1, width - _scale.ScrollBarWidth);
            height = content.Arrange(width);
        }
        content.SetBounds(0, viewport.AutoScrollPosition.Y, width, height);
    }

    internal void FitTo(Rectangle area, Rectangle? over = null)
    {
        ClientSize = SetupWindowFit.Client(Preferred, Size - ClientSize, area);
        Location = SetupWindowFit.Centre(Size, area, over);
        Arrange();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitTo(SetupWindowFit.Area(Owner?.Bounds, Cursor.Position, r => Screen.FromRectangle(r).WorkingArea, p => Screen.FromPoint(p).WorkingArea), Owner?.Bounds);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _page?.Heading.Focus();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Build();
        FitTo(Screen.FromRectangle(e.SuggestedRectangle).WorkingArea, e.SuggestedRectangle);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // A held Enter must not advance through a preflight or confirm a review a second time.
        if (msg.Msg == 0x100 && (keyData & Keys.KeyCode) == Keys.Enter && ((long)msg.LParam & (1L << 30)) != 0)
            return true;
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
        Close();
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) _session.SaveForLater();
        base.OnFormClosing(e);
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
            Text = previouslyPreviewed
                ? "Already sent it? Paste the original answer in Storage Watch. If you’re sending it now, use a fresh session without file access or commands."
                : "Open a fresh session in the chosen agent and paste this exact request. Leave file access and commands off.",
            AutoSize = false, Height = _scale.S(58), Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, _scale.S(8)),
        };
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
        using var window = Auxiliary("Current Storage Watch findings", out _);
        var area = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var content = _pages.CurrentFindings(_session.State);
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
            ShowInTaskbar = false, ClientSize = new Size(Math.Min(ClientSize.Width, _scale.S(630)), Math.Min(ClientSize.Height, _scale.S(468))),
            Padding = new Padding(_scale.S(12)),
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
            if (!_close.IsCancellationRequested)
            {
                _close.Cancel();
                _close.Dispose();
            }
            _session.Changed -= Sync;
            _session.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _fonts?.Dispose();
    }
}
