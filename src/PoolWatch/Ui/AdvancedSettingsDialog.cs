using System.Globalization;
using PoolWatch.Engine;

namespace PoolWatch.Ui;

/// <summary>
/// Settings, Advanced: knowledge updates above the property grid, with the same Save. Every setting in the grid has a short
/// description, which the box under the grid shows for the selected one, the first included: the box shows two lines,
/// and at the dialog's own size each description fits in them (the user can drag the box taller). It edits the same
/// settings as the plain form (<see cref="SettingsEditor"/>). The growth alerts' list opens in its own editor, which shows
/// the description of each alert's two values the same way (<see cref="GrowthRulesEditor"/>). Created on first use, reused
/// while Settings is open, and disposed with it.
/// </summary>
internal sealed class AdvancedSettingsDialog : Form
{
    private readonly SettingsEditor _editor;
    private readonly UpdateCheck? _updates;
    private readonly Action? _knowledgeStatusChanged;
    private readonly PropertyGrid _grid = new() { Dock = DockStyle.Fill, ToolbarVisible = false };
    private readonly CheckBox _knowledge = new() { Text = "Check GitHub daily for knowledge updates", AutoSize = true };
    private readonly Button _checkKnowledge = new() { Text = "Check now", AutoSize = true };
    private readonly Label _knowledgeHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    private readonly Label _storageStatus = new() { AutoSize = true, Text = "Storage Watch" };
    private readonly Label _memoryStatus = new() { AutoSize = true, Text = "Memory Watch" };
    private bool _checking;
    private int _statusRead;

    /// <summary>The growth alerts' list opens in an editor that shows each value's description (<see cref="GrowthRulesEditor"/>).</summary>
    static AdvancedSettingsDialog() => GrowthRulesEditor.Register();

    public AdvancedSettingsDialog(SettingsEditor editor, UpdateCheck? updates = null)
    {
        _editor = editor;
        _updates = updates;
        Text = "AI Dev Companion settings: Advanced";
        Icon = TrayIcons.App;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        Size = LogicalToDeviceUnits(new Size(680, 640));
        MinimumSize = LogicalToDeviceUnits(new Size(480, 360));

        _grid.SelectedObject = editor.Edit;
        var save = new Button { Text = "Save", AutoSize = true, Margin = Px(4, 4, 4, 4) };
        save.Click += (_, _) => editor.Actions.Guarded(this, "Save settings", () => { editor.Save(this); _grid.Refresh(); SyncKnowledgePreference(); });
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel, Margin = Px(4, 4, 4, 4) };
        CancelButton = close;
        var note = new Label
        {
            Text = "Save applies automatic clearing, the token-leak guard, notifications, release notices, knowledge updates, records and their cleanup at once. Other settings apply the next time AI Dev Companion starts.",
            AutoSize = true, MaximumSize = new Size(LogicalToDeviceUnits(420), 0), ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Left, Margin = Px(4, 8, 4, 4),
        };
        var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3, RowCount = 1, Padding = Px(8, 6, 8, 8) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Controls.Add(note, 0, 0);
        bar.Controls.Add(save, 1, 0);
        bar.Controls.Add(close, 2, 0);
        Controls.Add(_grid);
        Controls.Add(bar);
        Controls.Add(KnowledgePanel());
        if (_updates is not null)
        {
            var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _knowledgeStatusChanged = () => ui.Post(state => { if (!IsDisposed && Visible) _ = RefreshKnowledgeStatus(); }, null);
            _updates.KnowledgeStatusChanged += _knowledgeStatusChanged;
        }
        VisibleChanged += (_, _) =>
        {
            if (!Visible) return;
            _grid.Refresh(); // the plain form may have changed the same settings
            SyncKnowledgePreference();
            _ = RefreshKnowledgeStatus();
        };
        SyncKnowledgePreference();
    }

    private Control KnowledgePanel()
    {
        var heading = new Label { Text = "Knowledge updates", AutoSize = true };
        var rows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = Px(8, 6, 8, 8) };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void AddFullRow(Control control, int row)
        {
            rows.Controls.Add(control, 0, row);
            rows.SetColumnSpan(control, 2);
        }
        AddFullRow(heading, 0);
        _knowledge.Anchor = AnchorStyles.Left;
        rows.Controls.Add(_knowledge, 0, 1);
        rows.Controls.Add(_checkKnowledge, 1, 1);
        AddFullRow(_knowledgeHint, 2);
        AddFullRow(_storageStatus, 3);
        AddFullRow(_memoryStatus, 4);
        rows.SizeChanged += (_, _) =>
        {
            int width = Math.Max(1, rows.ClientSize.Width - rows.Padding.Horizontal - LogicalToDeviceUnits(8));
            _knowledgeHint.MaximumSize = _storageStatus.MaximumSize = _memoryStatus.MaximumSize = new Size(width, 0);
        };
        _knowledge.CheckedChanged += (_, _) =>
        {
            _editor.Edit.CheckForKnowledgeUpdates = _knowledge.Checked;
            UpdateKnowledgeControls();
        };
        _checkKnowledge.Click += async (_, _) => await CheckKnowledgeNow();
        return rows;
    }

    internal void SyncKnowledgePreference()
    {
        _knowledge.Checked = _editor.Edit.CheckForKnowledgeUpdates;
        UpdateKnowledgeControls();
    }

    private void UpdateKnowledgeControls()
    {
        _checkKnowledge.Enabled = _updates is not null && !_checking && _knowledge.Checked && _editor.KnowledgeUpdatesEnabled;
        _knowledgeHint.Text = _updates is null ? "Knowledge checks are unavailable in this session." :
            _checking ? "Checking GitHub…" :
            !_knowledge.Checked || !_editor.KnowledgeUpdatesEnabled ? "Save with knowledge updates turned on to use Check now." :
            "GitHub supplies recognition rules and explanations. Save applies changes to this setting at once.";
    }

    private async Task CheckKnowledgeNow()
    {
        if (_updates is null) return;
        _checking = true;
        UpdateKnowledgeControls();
        try { await _updates.CheckKnowledgeNow(); }
        finally
        {
            if (!IsDisposed)
            {
                _checking = false;
                UpdateKnowledgeControls();
                if (Visible) await RefreshKnowledgeStatus();
            }
        }
    }

    private async Task RefreshKnowledgeStatus()
    {
        if (_updates is null) return;
        int read = ++_statusRead;
        var (storage, memory) = await _updates.ReadKnowledgeStatusAsync();
        if (IsDisposed || read != _statusRead) return;
        _storageStatus.Text = KnowledgeLine("Storage Watch", storage);
        _memoryStatus.Text = KnowledgeLine("Memory Watch", memory);
    }

    internal static string KnowledgeLine(string name, KnowledgeStatus status)
    {
        string last = status.LastSuccessfulCheckUtc is { } utc
            ? "Last successful check " + utc.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
            : "Never checked successfully";
        string outcome = status.Outcome switch
        {
            KnowledgeOutcome.Installed => "Updated",
            KnowledgeOutcome.Current => "Up to date",
            KnowledgeOutcome.Unavailable => "Could not check",
            KnowledgeOutcome.Cancelled => "Check cancelled",
            _ => "",
        };
        string details = $"{name}  ·  Version {status.Revision ?? "unavailable"}  ·  {last}";
        return outcome.Length == 0 ? details : details + "  ·  " + outcome;
    }

    private Padding Px(int l, int t, int r, int b) => new(LogicalToDeviceUnits(l), LogicalToDeviceUnits(t), LogicalToDeviceUnits(r), LogicalToDeviceUnits(b));

    /// <summary>Closing hides the dialog (it is reused while Settings is open); the plain form disposes it.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !Modal) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _updates is not null) _updates.KnowledgeStatusChanged -= _knowledgeStatusChanged;
        base.Dispose(disposing);
    }
}
