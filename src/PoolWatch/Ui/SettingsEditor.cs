using System.Text.Json;
using PoolWatch.Analysis;
using PoolWatch.Core;
using PoolWatch.Engine;

namespace PoolWatch.Ui;

/// <summary>
/// The settings being edited, shared by the plain Settings form and the Advanced grid, and the one Save both use. Save
/// writes settings.json (<see cref="LiveSettings.SaveForNextStart"/>: never with --config, and with the service profiles
/// as they are then) and puts the automatic clear, the token-leak guard, release notices, knowledge updates, kernel pool notices and the
/// records (what PoolWatch keeps on disk, and when it is cleaned up) into effect at once
/// (<see cref="LiveSettings"/>, so the next-clear line and Active changes are right straight away); every other setting
/// applies at PoolWatch's next start. Turning the automatic clear on first deals with any clear task of your own;
/// turning the guard on starts its sign-in check. A change made elsewhere while Settings is open (a suggestion, the setup
/// guide, Undo) is followed (<see cref="Follow"/>), and Save puts into effect only the parts changed here, so an older
/// copy never undoes such a change. Lives as long as one opening of Settings, and starts from what is saved
/// (<see cref="StartFrom"/>), so a change saved for the next start shows again and is never written back over. A Save that
/// changes the record mode or the cleanup's days is the owner's choice of what PoolWatch keeps on disk, as setup's Records
/// step is: setup.json records it, so after an upgrade from 1.0.0-beta.2 the Records step no longer opens by itself
/// (<see cref="AtOnceSettings.ChoosesRecords"/>).
/// </summary>
internal sealed class SettingsEditor
{
    private readonly AnalysisPipeline _analysis;
    private readonly LiveSettings _live;
    private readonly IShell _shell;
    private readonly Engine.Setup.RecommendationStore? _store;
    /// <summary>The settings as this opening of Settings last showed them: <see cref="Edit"/> without the edits made here.</summary>
    private readonly Settings _shown;

    /// <param name="store">setup.json, where a Save that changes the record mode or the cleanup records the owner's choice; null: not recorded.</param>
    public SettingsEditor(AnalysisPipeline analysis, UiActions actions, LiveSettings live, IShell shell, Engine.Setup.RecommendationStore? store = null)
    {
        _analysis = analysis;
        Actions = actions;
        _live = live;
        _shell = shell;
        _store = store;
        Edit = StartingCopy(live);
        _shown = Clone(Edit);
    }

    /// <summary>The edited copy.</summary>
    public Settings Edit { get; }
    public bool KnowledgeUpdatesEnabled => _live.Running.CheckForKnowledgeUpdates;

    public UiActions Actions { get; }

    private static Settings Clone(Settings s) => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!;

    /// <summary>
    /// What an opening of Settings starts from (<see cref="StartFrom"/>): settings.json as saved, else the running copy
    /// (with --config, which is never written, or a file that cannot be read).
    /// </summary>
    internal static Settings StartingCopy(LiveSettings live) => StartFrom(live.Saved() ?? Clone(live.Running), live.Running);

    /// <summary>
    /// What an opening of Settings edits: the <paramref name="saved"/> settings (deeper capture and the Advanced settings
    /// apply only at the next start, so they may differ from what runs), with the parts in effect at once as
    /// <paramref name="running"/> has them.
    /// </summary>
    internal static Settings StartFrom(Settings saved, Settings running)
    {
        AtOnceSettings.Of(running).ApplyTo(saved);
        // The urgent clear's box as Settings offers it (Settings.UrgentAsOffered): still to be chosen after an upgrade with
        // automatic clearing off, ticked, its default, so a Save that turns clearing on chooses it as the box shows. A Save
        // that leaves the automatic clear alone puts back what is in effect (AtOnceSettings.ToApply): still to be chosen.
        saved.AutoClearUrgent = saved.UrgentAsOffered();
        saved.Normalize();
        return saved;
    }

    /// <summary>A change put into effect elsewhere while Settings is open (UI thread): the edited copy and what Settings showed follow it.</summary>
    public void Follow(Action<Settings> change)
    {
        change(Edit);
        change(_shown);
        Edit.Normalize();
        _shown.Normalize();
    }

    public void Save(IWin32Window owner)
    {
        Edit.Normalize();
        var running = AtOnceSettings.Of(_live.Running);
        var apply = ToApply();
        string? clearStaysOff = apply.TurnsClearOn(running) ? ClearTaskStays(owner) : null;
        if (clearStaysOff is not null) apply = apply with { AutoClear = apply.AutoClear with { Enabled = false } };
        bool kept = Commit(apply);
        // Turned off: the guard also puts back the Windows setting it changed when Windows allows it (Save was clicked here,
        // so PoolWatch is in front), and says what happened.
        string? guardOff = null;
        if (apply.TurnsGuardOn(running)) _ = _shell.StartTokenGuard(); // a notice only when it needs the user's click
        else if (apply.TurnsGuardOff(running)) guardOff = _analysis.Diagnostics.Guard.TurnOff();
        _analysis.Diagnostics.Cache.RefreshStatus();
        string said = kept ? SimpleSettings.Saved : SimpleSettings.NotSavedWithConfig;
        foreach (string? more in new[] { guardOff, clearStaysOff })
            if (more is not null) said += "\n\n" + more;
        MessageBox.Show(owner, said, "AI Dev Companion");
    }

    /// <summary>What Save puts into effect now (<see cref="AtOnceSettings.ToApply"/>): each part changed here, the rest as it is in effect.</summary>
    internal AtOnceSettings ToApply() => AtOnceSettings.ToApply(AtOnceSettings.Of(_shown), AtOnceSettings.Of(Edit), AtOnceSettings.Of(_live.Running));

    /// <summary>
    /// Save's writes, once <paramref name="apply"/> is final (the automatic clear kept off when your own clear task stays):
    /// every setting to settings.json for the next start (nothing with --config), <paramref name="apply"/>'s at once, and,
    /// when the record mode or the cleanup's days changed here, setup.json's record that the owner chose what PoolWatch
    /// keeps on disk (also with --config: setup's Records step records its choice the same way). True when settings.json
    /// was written.
    /// </summary>
    internal bool Commit(AtOnceSettings apply)
    {
        bool chose = AtOnceSettings.Of(_shown).ChoosesRecords(AtOnceSettings.Of(Edit));
        apply.ApplyTo(Edit);
        bool kept = _live.SaveForNextStart(Edit); // every setting, for the next start (nothing with --config)
        _live.Apply("Settings", apply.ApplyTo);   // and these at once
        apply.ApplyTo(_shown);
        if (chose) _store?.MarkRecordsChosen(DateTime.UtcNow);
        return kept;
    }

    /// <summary>
    /// Before the automatic clear goes on: finds any clear task of your own (RAMMap in a scheduled task), shows it, and
    /// removes it only on a yes (recorded first, so Active changes can put it back). Null when none is left; else why the
    /// automatic clear stays off: your No, the reason PoolWatch kept the task, or no administrator rights.
    /// </summary>
    private string? ClearTaskStays(IWin32Window owner)
    {
        if (!CacheHelper.IsElevated) return UiActions.NotElevated;
        return Actions.LegacyInProcess(owner, "Settings", out string? note) == CacheHelper.LegacyOutcome.Kept
            ? note ?? "Your own clear task stays, so automatic clearing in the app stays off (the two should not both run)."
            : null;
    }
}

/// <summary>
/// The automatic clear's settings, which take effect together (the urgent clear's among them, with whether it is still to
/// be chosen after an upgrade: a Save that changes the automatic clear writes the urgent clear as Settings showed it, and
/// so chooses it; one that leaves the automatic clear alone leaves both as they are in effect). <paramref name="Urgent"/>
/// and <paramref name="UrgentAsk"/> have no default: a construction that left one out would turn a clear the owner turned
/// off on again, or settle a choice the owner never made.
/// </summary>
internal sealed record AutoClearSettings(bool Enabled, double EveryHours, double PoolGb, double MinMinutes, string Mode, bool Urgent, bool UrgentAsk)
{
    public static AutoClearSettings Of(Settings s) =>
        new(s.AutoClearEnabled, s.AutoClearEveryHours, s.AutoClearPoolGb, s.AutoClearMinMinutes, s.AutoClearMode, s.AutoClearUrgent, s.AutoClearUrgentAsk);

    /// <summary>
    /// Writes each value, one after the other. On the running settings the sampler reads them meanwhile, so the switch
    /// is written first, off, when clearing goes off or when any value here differs from the one the settings hold, and
    /// last, on, when clearing is on: off, the values, on. So the settings never hold clearing on with values other than
    /// the ones saved before or the ones saved now (written with the switch left on, a Save from one rule to another
    /// passed through mixes of the two, such as the new rule with the urgent clear as it was before, on although its box
    /// was unticked). A Save that changes nothing writes each value as it is and never turns the switch off. This is
    /// about what the settings hold, not what a sample reads: one that read the switch just before a Save may still read
    /// values from before it and from after it.
    /// </summary>
    public void ApplyTo(Settings s)
    {
        if (!Enabled || AutoClearSettings.Of(s) != this) s.AutoClearEnabled = false;
        s.AutoClearEveryHours = EveryHours;
        s.AutoClearPoolGb = PoolGb;
        s.AutoClearMinMinutes = MinMinutes;
        s.AutoClearMode = Mode;
        s.AutoClearUrgent = Urgent;
        s.AutoClearUrgentAsk = UrgentAsk;
        if (Enabled) s.AutoClearEnabled = true;
    }
}

/// <summary>
/// The settings Save puts into effect at once, in the parts the owner changes together: the automatic clear (all its
/// values), the token-leak guard, release notices, knowledge updates, the kernel pool notices (which the tray reads at each notice), what
/// PoolWatch keeps on disk (which the engine reads at each write: turned on, the day's files start with the next sample;
/// turned off, they are closed at once) and when reports and records are cleaned up (read at each retention check).
/// Every other setting applies at the next start.
/// </summary>
internal sealed record AtOnceSettings(AutoClearSettings AutoClear, bool TokenGuard, bool CheckForUpdates, PoolNoticeLevel PoolNotices,
    RecordMode Records, int RetentionDays, bool CheckForKnowledgeUpdates)
{
    public static AtOnceSettings Of(Settings s) => new(AutoClearSettings.Of(s), s.TokenGuardEnabled, s.CheckForUpdates, s.PoolNotices,
        s.RecordMode, s.RetentionDays, s.CheckForKnowledgeUpdates);

    public void ApplyTo(Settings s)
    {
        AutoClear.ApplyTo(s);
        s.TokenGuardEnabled = TokenGuard;
        s.CheckForUpdates = CheckForUpdates;
        s.CheckForKnowledgeUpdates = CheckForKnowledgeUpdates;
        s.PoolNotices = PoolNotices;
        s.RecordMode = Records;
        s.RetentionDays = RetentionDays;
    }

    /// <summary>The automatic clear goes from off to on: a clear task of your own is dealt with first.</summary>
    public bool TurnsClearOn(AtOnceSettings running) => AutoClear.Enabled && !running.AutoClear.Enabled;

    /// <summary>The guard goes from off to on: its sign-in check starts, once (each start after a finished check runs a new one).</summary>
    public bool TurnsGuardOn(AtOnceSettings running) => TokenGuard && !running.TokenGuard;

    /// <summary>The guard goes from on to off: it stops putting Windows' setting back, as Undo does.</summary>
    public bool TurnsGuardOff(AtOnceSettings running) => !TokenGuard && running.TokenGuard;

    /// <summary>
    /// Settings changed what PoolWatch keeps on disk (<paramref name="edited"/>'s record mode or cleanup days differ from what
    /// it showed, these): the owner's choice, as setup's Records step records it. A Save that changes neither (another
    /// setting only) chooses nothing.
    /// </summary>
    public bool ChoosesRecords(AtOnceSettings edited) => edited.Records != Records || edited.RetentionDays != RetentionDays;

    /// <summary>
    /// What Save puts into effect: each part Settings changed (<paramref name="edited"/> differs from what it showed,
    /// <paramref name="shown"/>), and for each part it left alone what is in effect now (<paramref name="running"/>), which
    /// a suggestion, the setup guide or Undo may have changed while Settings was open.
    /// </summary>
    public static AtOnceSettings ToApply(AtOnceSettings shown, AtOnceSettings edited, AtOnceSettings running) => new(
        edited.AutoClear != shown.AutoClear ? edited.AutoClear : running.AutoClear,
        edited.TokenGuard != shown.TokenGuard ? edited.TokenGuard : running.TokenGuard,
        edited.CheckForUpdates != shown.CheckForUpdates ? edited.CheckForUpdates : running.CheckForUpdates,
        edited.PoolNotices != shown.PoolNotices ? edited.PoolNotices : running.PoolNotices,
        edited.Records != shown.Records ? edited.Records : running.Records,
        edited.RetentionDays != shown.RetentionDays ? edited.RetentionDays : running.RetentionDays,
        edited.CheckForKnowledgeUpdates != shown.CheckForKnowledgeUpdates ? edited.CheckForKnowledgeUpdates : running.CheckForKnowledgeUpdates);
}
