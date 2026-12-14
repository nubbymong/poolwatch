using System.Globalization;
using PoolWatch.Core.Storage;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

internal sealed class StorageWatchPages(SetupScale scale, SetupFonts fonts)
{
    internal sealed record AgentFields(ComboBox Choice, CheckBox Consent, SetupButton Preview, TextBox Response, TextBlock ResponseHelp);
    internal sealed record Page(StorageColumn Content, StorageHeading Heading, AgentFields? Agent, SetupButton? CheckAgain,
        SetupButton? AgentReview = null);
    private sealed record Profile(AgentChoice Agent, string Text)
    {
        public override string ToString() => Text;
    }

    private static readonly (SetupIcon Icon, string Title, string Body)[] MemoryTools =
    [
        (SetupIcon.Pool, "Memory monitoring", "Track RAM use and investigate kernel pool growth."),
        (SetupIcon.Sweep, "Standby cache", "Clear cached data from memory yourself or set a rule."),
        (SetupIcon.Wrench, "Known issues and fixes", "Investigate memory leaks and choose which fixes to apply."),
        (SetupIcon.Layers, "Background activity", "Review services, scheduled tasks and startup apps."),
        (SetupIcon.Doc, "Reports and history", "Look back at memory trends and review incident reports."),
    ];

    private static IEnumerable<Profile> EligibleProfiles(StorageBaseline state)
    {
        foreach (var agent in new[] { AgentChoice.Codex, AgentChoice.ClaudeCode })
        {
            if (!StorageReview.Eligible(state, agent) || StorageReview.Recommendation(state, agent) is not { } choice) continue;
            string name = agent == AgentChoice.Codex ? "Codex CLI" : "Claude Code CLI";
            yield return new Profile(agent, $"{name} ({choice.Model}, {choice.Effort})");
        }
    }

    public Page Build(StorageWizardSession session, Action preview, Action viewFindings, Action<Action> editAgent)
    {
        var state = session.State;
        string title = session.AccountUnavailable ? "Storage Watch unavailable" :
            session.LoadFailed ? "Saved setup unavailable" : state.Step switch
        {
            StorageStep.Welcome => session.Upgrade ? "PoolWatch is now AI Dev Companion" : "Welcome to AI Dev Companion",
            StorageStep.Purpose => "Maintaining the perfect environment for agentic coding",
            StorageStep.DriveProblem => "How coding agents affect your drives",
            StorageStep.DriveActivity => "Where the work builds up",
            StorageStep.Causes => "What’s safe to delete?",
            StorageStep.Overview => "How the app is organised",
            StorageStep.Invitation => "Set up Storage Watch",
            StorageStep.Environment => "Check your environment",
            StorageStep.EnvironmentFacts => "Drives and file systems",
            StorageStep.FindApps => "Check coding apps",
            StorageStep.InstalledApps => "Installed coding apps",
            StorageStep.CurrentUse => "Which coding tools do you still use?",
            StorageStep.AgentCheck => "Optional agent review",
            StorageStep.Review => "Review your results",
            _ => "Storage Watch baseline",
        };
        var heading = new StorageHeading { Text = title, Font = fonts.Hero, ForeColor = SetupTheme.Ink, Margin = Padding.Empty };
        var page = Column(12, 34, 28, 34, 20);
        page.Controls.Add(heading);
        if (session.AccountUnavailable)
        {
            Body(page, "Storage Watch needs the same Windows account as your desktop. No setup data was opened.");
            return new(page, heading, null, null);
        }
        if (session.LoadFailed)
        {
            string recovery = session.CanStartAgain ? " Start again sets the saved setup aside." : "";
            Body(page, "Close and reopen Storage Watch to retry loading your setup." + recovery);
            return new(page, heading, null, null);
        }

        if (state.Step is StorageStep.Purpose or StorageStep.DriveProblem or StorageStep.DriveActivity or StorageStep.Causes or StorageStep.Overview)
            Link(page, "Skip to setup", session.SkipToSetup);

        AgentFields? fields = null;
        SetupButton? checkAgain = null;
        SetupButton? agentReview = null;
        switch (state.Step)
        {
            case StorageStep.Welcome:
                Welcome(page, session.Upgrade);
                Link(page, "Read more", () => session.OpenDetails());
                break;
            case StorageStep.Purpose: Purpose(page, session.Upgrade); break;
            case StorageStep.DriveProblem: DriveProblem(page); break;
            case StorageStep.DriveActivity: DriveActivity(page); break;
            case StorageStep.Causes: Cleanup(page); break;
            case StorageStep.Overview: Overview(page); break;
            case StorageStep.Invitation: Invitation(page); break;
            case StorageStep.Environment: EnvironmentPreflight(page); break;
            case StorageStep.EnvironmentFacts: EnvironmentResults(page, state.Environment); break;
            case StorageStep.FindApps: InstallationPreflight(page); break;
            case StorageStep.InstalledApps:
                Inventory(page, state.Inventory);
                if (!state.PlanConfirmed && state.Inventory is { Rows.Length: > 0 }) Link(page, "Review results", session.ReviewLocally);
                break;
            case StorageStep.CurrentUse: agentReview = CurrentUse(page, session); break;
            case StorageStep.AgentCheck: fields = AgentCheck(page, session, preview, viewFindings, editAgent); break;
            case StorageStep.Review:
                Body(page, state.PlanConfirmed ? "Local records and the agent’s selections." : "Results from local checks.");
                Findings(page, state);
                break;
            case StorageStep.Confirmed:
                Body(page, "Saved on this PC as a one-time snapshot.");
                Findings(page, state);
                break;
        }

        if (state.Step == StorageStep.Environment && state.Environment is not null ||
            state.Step == StorageStep.FindApps && state.Inventory is not null)
        {
            Body(page, "Next shows your saved results. To refresh those results, choose Check again.");
            checkAgain = ActionButton(page, "Check again");
            checkAgain.Click += async (_, _) => await session.CheckAgainAsync();
        }
        return new(page, heading, fields, checkAgain, agentReview);
    }

    private void Welcome(StorageColumn page, bool upgrade)
    {
        if (!upgrade)
        {
            Lead(page, "Keep Windows responsive during long coding sessions and learn where your coding tools keep their files.");
            var cleanMark = new StorageAppMark(scale.S(62));
            cleanMark.Margin = new Padding(0, scale.S(12), 0, scale.S(12));
            page.Controls.Add(cleanMark);
            Detail(page, SetupIcon.Pool, "Memory Watch", "Your dashboard keeps the tools you set up for memory, background activity and reports.");
            Detail(page, SetupIcon.Drive, "Storage Watch", "Start with a one-time look at your drives and coding tool installations.");
            return;
        }

        Lead(page, "We’re the same developers who built PoolWatch. The app is free and open source, and always will be.");
        var marks = new StorageRow(scale.S(10), 2, 1, 2) { Margin = new Padding(0, scale.S(16), 0, scale.S(15)) };
        var pool = Column(6);
        pool.Controls.Add(new StorageAppMark(scale.S(48), previous: true));
        pool.Controls.Add(new Label { Text = "PoolWatch", TextAlign = ContentAlignment.TopCenter, Font = fonts.Card, MinimumSize = new Size(0, scale.S(34)), Margin = Padding.Empty });
        var companion = Column(6);
        companion.Controls.Add(new StorageAppMark(scale.S(48)));
        companion.Controls.Add(new Label { Text = "AI Dev Companion", TextAlign = ContentAlignment.TopCenter, Font = fonts.Card, MinimumSize = new Size(0, scale.S(34)), Margin = Padding.Empty });
        var arrow = new StorageGlyph(SetupIcon.Arrow, scale.S(24));
        var middle = Column(0, 0, 12, 0, 0);
        middle.Controls.Add(arrow);
        marks.Controls.AddRange([pool, middle, companion]);
        page.Controls.Add(marks);
        Subhead(page, "Your existing setup");
        Detail(page, SetupIcon.Check, null, "Your settings and reports carry over.");
        Detail(page, SetupIcon.Check, null, "Your existing rules keep running as before.");
        Detail(page, SetupIcon.Check, null, "You can review and reverse supported changes in Active changes.");
    }

    private void Purpose(StorageColumn page, bool upgrade)
    {
        Lead(page, upgrade
            ? "PoolWatch already includes these Memory Watch tools. They help keep Windows responsive during long coding sessions."
            : "These Memory Watch tools help keep Windows responsive during long coding sessions.");
        Section(page, SetupIcon.Pool, "Memory Watch");
        foreach (var (icon, title, body) in MemoryTools) Detail(page, icon, title, body);
    }

    private void DriveProblem(StorageColumn page)
    {
        Lead(page, "Coding agents write files in several places, often keeping one drive busier than the others.");
        var diagram = Column(8, 14, 12, 14, 12);
        diagram.BackColor = SetupTheme.Soft;
        Section(diagram, SetupIcon.Branch, "One coding project");
        Route("Build files", "Busier drive");
        Route("Temporary files", "Busier drive");
        Route("Cached files", "Second drive");
        page.Controls.Add(diagram);
        Body(page, "As files build up, it gets harder to tell which ones your projects still need.");

        void Route(string files, string drive)
        {
            var row = new StorageRow(scale.S(7), 5, -scale.S(20), 5) { Margin = Padding.Empty };
            row.Controls.AddRange([IconRow(SetupIcon.Folder, null, files), new StorageGlyph(SetupIcon.Arrow, scale.S(18)),
                IconRow(SetupIcon.Drive, null, drive)]);
            diagram.Controls.Add(row);
        }
    }

    private void DriveActivity(StorageColumn page)
    {
        Lead(page, "Coding agents leave different kinds of files as you work.");
        Detail(page, SetupIcon.Folder, "Temporary files build up", "Tools save and remove temporary files in different ways.");
        Detail(page, SetupIcon.Branch, "Worktrees can outlast a task", "Extra working copies can keep their own build files and caches.");
        Detail(page, SetupIcon.Activity, "Uneven workloads", "Some drives handle more write activity than others.");
        Detail(page, SetupIcon.Drive, "Drive health and wear", "Repeated writes can wear an SSD that still has space.");
        Detail(page, SetupIcon.List, "Housekeeping rules vary", "Each tool has its own cleanup rules.");
        Detail(page, SetupIcon.Clock, "Tools change over time", "New versions can leave folders from older releases behind.");
    }

    private void Cleanup(StorageColumn page)
    {
        Lead(page, "An old worktree can hold your only copy of a change. Sorting through years of files can take time.");
        Detail(page, SetupIcon.Windows, "Windows temporary file checks", "Windows checks specific locations. Projects can still need the files it finds.");
        Detail(page, SetupIcon.Activity, "Agent searches can stall a session", "A large search for unused files can put enough pressure on memory to freeze your session.");
        Note(page, SetupIcon.Info, null, "By default, Storage Sense clears files when space is low. Regular housekeeping helps keep cleanup predictable.");
    }

    private void Overview(StorageColumn page)
    {
        var brand = new StorageRow(0, 1, 2, 1) { Margin = Padding.Empty };
        brand.Controls.AddRange([new Panel { MinimumSize = new Size(0, 1) }, new BrandBanner(scale.S(200)) { Font = fonts.Brand },
            new Panel { MinimumSize = new Size(0, 1) }]);
        page.Controls.Add(brand);
        var branches = new StorageRow(scale.S(12), 1, 1) { Margin = Padding.Empty };
        var memory = Column(7, 12, 12, 12, 12);
        memory.BackColor = SetupTheme.Soft;
        Section(memory, SetupIcon.Pool, "Memory Watch");
        foreach (var (_, title, _) in MemoryTools) Body(memory, title);
        var storage = Column(10, 12, 12, 12, 12);
        storage.BackColor = SetupTheme.AccentSoft;
        Section(storage, SetupIcon.Drive, "Storage Watch");
        Body(storage, "See the drives and installation clues for your coding tools.");
        Body(storage, "You can set up a baseline or come back later.");
        branches.Controls.AddRange([memory, storage]);
        page.Controls.Add(branches);
    }

    private void Invitation(StorageColumn page)
    {
        Lead(page, "Create a one-time baseline of your drives, file systems and installed coding tools.");
        Body(page, "Setup reads existing records while you work. Checking for knowledge updates contacts GitHub without sending PC data.");
    }

    private void EnvironmentPreflight(StorageColumn page)
    {
        Body(page, "Reads existing Windows drive, file system and Linux on Windows (WSL) records. You can keep your apps open.");
        Body(page, "Hyper-V and VMware virtual machines and containers are outside this check.");
    }

    private void EnvironmentResults(StorageColumn page, StorageEnvironment? environment)
    {
        Section(page, SetupIcon.Drive, "Windows drives");
        if (environment is { Drives.Length: > 0 })
            Table(page, "Windows drives", [("Drive", 20), ("Label", 50), ("File system", 30)],
                environment.Drives.Select(row => new[] { Known(row.Drive), Known(row.Label), Known(row.FileSystem) }));
        else
            Body(page, "No drive records were found.");

        Section(page, SetupIcon.Layers, "Linux on Windows");
        if (environment is { Linux.Length: > 0 })
            Table(page, "Linux on Windows", [("Distribution", 70), ("Type", 30)],
                environment.Linux.Select(row => new[] { Known(row.Name), Known(row.Type) }));
        else
            Body(page, "No Linux on Windows records were found.");

        Note(page, SetupIcon.Info, null, "Linux storage can share a physical drive with Windows. No Linux system was started.");
        if (environment is null or { Partial: true })
            Body(page, "Some records could not be read. Go Back to check again.");
    }

    private void InstallationPreflight(StorageColumn page)
    {
        Body(page, "Checks Windows installation records and known locations for desktop apps and command-line tools.");
        Body(page, "You can keep your apps open. The check skips projects and whole-drive searches. It may miss custom or portable installs.");
    }

    private void Inventory(StorageColumn page, InstallationInventory? inventory, bool canRetry = true)
    {
        if (inventory is { Rows.Length: > 0 })
        {
            var display = DisplayNames(inventory.Rows);
            Table(page, "Installed coding apps", [("Product", 23), ("Variant", 21), ("Installation method", 39), ("Install drive", 17)],
                inventory.Rows.Select(row => new[] { display[row.Id], row.Variant, Method(row), Known(row.Drive) }));
            if (inventory.Rows.Any(r => r.Confidence == MethodEvidence.Likely && r.Method == "npm"))
                Body(page, "Likely npm means that the global package layout matches npm.");
        }
        else
            Body(page, "No coding app installations were found.");
        Body(page, "Tools in Linux weren’t checked. Some custom or portable installs can be missed.");
        if (inventory is null or { Partial: true })
            Body(page, canRetry
                ? "Some sources could not be checked. Return to Check coding apps to retry."
                : "Some sources could not be checked.");
    }

    private SetupButton? CurrentUse(StorageColumn page, StorageWizardSession session)
    {
        Body(page, "Optional. Include tools you use today, even occasionally.");
        foreach (var row in (session.State.Inventory?.Rows ?? []).DistinctBy(row => row.VariantId))
        {
            string name = $"{row.Product} · {row.Variant}";
            var picker = new ComboBox
            {
                Name = row.VariantId,
                AccessibleName = $"Current use of {row.Product} {row.Variant}", DropDownStyle = ComboBoxStyle.DropDownList,
                Font = fonts.Body, IntegralHeight = true,
            };
            picker.Items.AddRange(["Unanswered", "In use", "Not in use", "Unsure"]);
            picker.SelectedIndex = (int)session.State.Usage.GetValueOrDefault(row.VariantId);
            picker.SelectedIndexChanged += (_, _) => session.SetUse(row.VariantId, (ToolUse)picker.SelectedIndex);
            var line = new StorageRow(scale.S(12), 3, 2) { Margin = Padding.Empty };
            line.Controls.AddRange([Text(name, fonts.Bold), picker]);
            page.Controls.Add(line);
        }
        var codex = StorageKnowledge.AgentVariant(AgentChoice.Codex);
        var claude = StorageKnowledge.AgentVariant(AgentChoice.ClaudeCode);
        if (session.State.Inventory?.Rows.Any(row => row.VariantId == codex || row.VariantId == claude) != true) return null;

        Body(page, "Mark Codex CLI or Claude Code CLI In use to enable the optional agent review.");
        var agent = ActionButton(page, "Agent review");
        agent.Click += (_, _) => session.OpenAgentReview();
        return agent;
    }

    private AgentFields? AgentCheck(StorageColumn page, StorageWizardSession session, Action preview, Action viewFindings, Action<Action> editAgent)
    {
        Link(page, "Use local results", session.ReviewLocally);
        Link(page, "View evidence", viewFindings);
        if (session.State.Findings.Length > 0)
        {
            Body(page, "Response accepted. Choose Next to review it.");
            var discard = ActionButton(page, "Clear response");
            discard.Click += (_, _) => session.Consent(false);
            return null;
        }
        var available = EligibleProfiles(session.State).ToArray();
        if (available.Length == 0)
        {
            Body(page, "Agent review requires Codex CLI or Claude Code CLI marked In use.");
            return null;
        }

        Subhead(page, "Choose your coding agent");
        var choices = new ComboBox { AccessibleName = "Coding agent and model", DropDownStyle = ComboBoxStyle.DropDownList, Font = fonts.Body };
        choices.Items.Add(new Profile(AgentChoice.None, "Choose an agent"));
        choices.Items.AddRange(available);
        choices.SelectedIndex = 0;
        choices.SelectedIndexChanged += (_, _) =>
        {
            if (choices.SelectedItem is Profile profile) editAgent(() => session.SelectAgent(profile.Agent));
        };
        page.Controls.Add(choices);
        Body(page, "Send the request yourself. It can count against your plan usage.");
        var consent = new CheckBox
        {
            Text = "I have access and agree to use my plan.",
            AccessibleName = "I have access to the chosen model and agree to use my plan.",
            Font = fonts.Body, AutoSize = false, Margin = Padding.Empty,
            MinimumSize = new Size(0, scale.S(40)), UseVisualStyleBackColor = true,
        };
        consent.CheckedChanged += (_, _) => editAgent(() => session.Consent(consent.Checked));
        page.Controls.Add(consent);
        var request = ActionButton(page, "Preview request");
        request.Click += (_, _) => preview();
        Subhead(page, "Paste the agent’s response");
        var responseHelp = Text("", fonts.Body);
        page.Controls.Add(responseHelp);
        var response = new TextBox
        {
            AccessibleName = "Agent response", Font = fonts.Body, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
            MinimumSize = new Size(0, scale.S(80)), MaxLength = 16 * 1024 + 1, Margin = Padding.Empty,
        };
        page.Controls.Add(response);
        return new(choices, consent, request, response, responseHelp);
    }

    public StorageColumn CurrentFindings(StorageBaseline state)
    {
        var page = Column(12, 24, 20, 24, 20);
        Findings(page, state);
        return page;
    }

    private void Findings(StorageColumn page, StorageBaseline state)
    {
        var inventory = state.Inventory;
        Section(page, SetupIcon.Layers, "Installation inventory");
        Inventory(page, inventory, canRetry: state.Step != StorageStep.Confirmed);
        if (inventory is not { Rows.Length: > 0 }) return;
        Section(page, SetupIcon.Clock, "Installation timeline");
        Body(page, "Dates may reflect updates, registrations or copies. First-install dates are unknown.");
        var names = DisplayNames(inventory.Rows);
        string ForRow(Installation row) => $"{names[row.Id]} · {row.Variant}";
        var agent = state.PlanConfirmed && state.Findings.Length > 0
            ? state.Findings.ToDictionary(row => row.Id, StringComparer.Ordinal)
            : null;
        (string, int)[] columns = agent is null
            ? [("Date", 24), ("Installation", 38), ("Local evidence", 38)]
            : [("Date", 20), ("Installation", 27), ("Local evidence", 31), ("Agent choice", 22)];
        var timeline = inventory.Rows.SelectMany(row =>
                row.Evidence.Where(e => e.Date is not null).DefaultIfEmpty().Select(fact => (Row: row, Fact: fact)))
            .OrderBy(entry => entry.Fact is null)
            .ThenBy(entry => entry.Fact?.Date)
            .ThenBy(entry => entry.Row.Id, StringComparer.Ordinal);
        Table(page, "Dated installation evidence", columns, timeline.Select(entry =>
        {
            var clue = entry.Fact;
            string[] local = [clue?.Date?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "Undated",
                ForRow(entry.Row), Basis(clue?.Kind)];
            if (agent is null) return local;

            var suggestion = agent[entry.Row.Id];
            string review = suggestion.Date is null ? "Unknown" :
                clue is not null && suggestion.Date == clue.Date && suggestion.Basis == clue.Kind ? "Selected" : "";
            return [.. local, review];
        }));
        if (agent is not null)
        {
            Section(page, SetupIcon.List, "Agent’s method review");
            Table(page, "Agent installation method review", [("Installation", 34), ("Suggested method", 30), ("Still unknown", 36)],
                inventory.Rows.Select(row =>
                {
                    var finding = agent[row.Id];
                    string gap = finding.Gap switch
                    {
                        "Method" => "Installation method",
                        "Date" => "Dated evidence",
                        "MethodAndDate" => "Installation method and dated evidence",
                        _ => "First installation date",
                    };
                    return new[] { ForRow(row), Known(finding.Method), gap };
                }));
        }
    }

    private static string Basis(string? basis) => basis switch
    {
        "WindowsEntry" or "RegistrationDate" => "Windows registration record",
        "WindowsPackage" or "PackageDate" => "Windows package record",
        "GlobalPackage" => "Global package record",
        "TargetCreated" => "File creation timestamp",
        null => "No dated record",
        _ => "Existing record",
    };

    private static string Method(Installation row)
    {
        if (row.Confidence == MethodEvidence.Confirmed) return Known(row.Method);
        if (row.Confidence == MethodEvidence.Likely) return $"Likely {row.Method}";
        if (row.Evidence.Any(e => e.Kind == "WindowsPackage")) return "Windows package · source unknown";
        if (row.Evidence.Any(e => e.Kind == "WindowsEntry")) return "Windows installation record · source unknown";
        if (row.Evidence.Any(e => e.Kind == "GlobalPackage")) return "Global package · source unknown";
        if (row.Evidence.Any(e => e.Kind == "TargetCreated")) return "Known location · source unknown";
        return "Unknown";
    }

    private static Dictionary<string, string> DisplayNames(Installation[] rows)
    {
        var repeated = rows.GroupBy(row => row.VariantId).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        return rows.ToDictionary(row => row.Id, row => repeated.Contains(row.VariantId) ? $"{row.Product} ({row.Id})" : row.Product, StringComparer.Ordinal);
    }

    private static string Known(string? value) => string.IsNullOrWhiteSpace(value) ? "Unknown" : value;

    private void Table(StorageColumn page, string name, (string Text, int Weight)[] columns, IEnumerable<string[]> rows) =>
        page.Controls.Add(new StorageTable(scale, fonts, name, columns, rows.ToArray()) { Margin = Padding.Empty });

    private TextBlock Text(string text, Font font) => new() { Text = text, Font = font, ForeColor = SetupTheme.Ink, Margin = Padding.Empty };
    private void Lead(StorageColumn page, string text) => page.Controls.Add(Text(text, fonts.Mission));
    private void Body(StorageColumn page, string text) => page.Controls.Add(Text(text, fonts.Body));
    private void Subhead(StorageColumn page, string text) => page.Controls.Add(Text(text, fonts.Card));
    private StorageColumn Column(int gap, int l = 0, int t = 0, int r = 0, int b = 0) =>
        new(scale.S(gap)) { Margin = Padding.Empty, Padding = new Padding(scale.S(l), scale.S(t), scale.S(r), scale.S(b)) };

    private void Link(StorageColumn page, string text, Action click)
    {
        var link = new LinkText { Text = text, Font = fonts.Body, ForeColor = SetupTheme.Accent, Margin = Padding.Empty };
        link.Click += (_, _) => click();
        page.Controls.Add(link);
    }

    private void Section(StorageColumn page, SetupIcon icon, string title) => page.Controls.Add(IconRow(icon, title, ""));

    private void Detail(StorageColumn page, SetupIcon icon, string? title, string body) => page.Controls.Add(IconRow(icon, title, body));

    private void Note(StorageColumn page, SetupIcon icon, string? title, string body)
    {
        var wrap = Column(0, 12, 10, 12, 10);
        wrap.BackColor = SetupTheme.AccentSoft;
        wrap.Controls.Add(IconRow(icon, title, body));
        page.Controls.Add(wrap);
    }

    private Control IconRow(SetupIcon icon, string? title, string body)
    {
        var row = new StorageRow(scale.S(9), -scale.S(20), 1) { Margin = Padding.Empty };
        var text = Column(2);
        if (title is not null) Subhead(text, title);
        if (body.Length > 0) Body(text, body);
        row.Controls.AddRange([new StorageGlyph(icon, scale.S(20)), text]);
        return row;
    }

    private SetupButton ActionButton(StorageColumn page, string text)
    {
        var button = new SetupButton(scale, fonts, text, primary: false, small: true) { Margin = Padding.Empty };
        page.Controls.Add(button);
        return button;
    }

    public static void SyncAgentChoices(ComboBox chooser, StorageBaseline state)
    {
        var profiles = EligibleProfiles(state).Prepend(new Profile(AgentChoice.None, "Choose an agent")).ToArray();
        if (!chooser.Items.Cast<Profile>().SequenceEqual(profiles))
        {
            chooser.Items.Clear();
            chooser.Items.AddRange(profiles);
        }

        int selected = Array.FindIndex(profiles, profile => profile.Agent == state.Agent);
        chooser.SelectedIndex = Math.Max(0, selected);
    }
}
