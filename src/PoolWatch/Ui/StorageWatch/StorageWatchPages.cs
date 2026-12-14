using System.Globalization;
using PoolWatch.Core.Storage;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

internal sealed class StorageWatchPages(SetupScale scale, SetupFonts fonts)
{
    internal sealed record AgentFields(ComboBox Choice, CheckBox Consent, SetupButton Preview, TextBox Response, TextBlock ResponseHelp);
    internal sealed record Page(StorageColumn Content, StorageHeading Heading, AgentFields? Agent, SetupButton? CheckAgain);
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
        string title = state.Step switch
        {
            StorageStep.Welcome => session.Upgrade ? "PoolWatch is now AI Dev Companion" : "Welcome to AI Dev Companion",
            StorageStep.Purpose => "Maintaining the perfect environment for agentic coding",
            StorageStep.Memory => "How coding agents affect your drives",
            StorageStep.Drives => "Where the work builds up",
            StorageStep.Causes => "What’s safe to delete?",
            StorageStep.Overview => "How the app is organised",
            StorageStep.Invitation => "Set up Storage Watch",
            StorageStep.Environment => "Your coding environment",
            StorageStep.EnvironmentFacts => "What we found",
            StorageStep.FindApps => "Finding your coding apps",
            StorageStep.InstalledApps => "Installed coding apps",
            StorageStep.CurrentUse => "Which coding tools do you still use?",
            StorageStep.AgentCheck => "One-time installation review",
            StorageStep.Review => "Review your Storage Watch baseline",
            _ => "Your Storage Watch baseline",
        };
        var heading = new StorageHeading { Text = title, Font = fonts.Hero, ForeColor = SetupTheme.Ink, Margin = Padding.Empty };
        var page = Column(12, 34, 28, 34, 20);
        page.Controls.Add(heading);
        AgentFields? fields = null;
        SetupButton? checkAgain = null;
        switch (state.Step)
        {
            case StorageStep.Welcome: Welcome(page, session.Upgrade); break;
            case StorageStep.Purpose: Purpose(page, session.Upgrade); break;
            case StorageStep.Memory: DriveProblem(page); break;
            case StorageStep.Drives: DriveCauses(page); break;
            case StorageStep.Causes: Cleanup(page); break;
            case StorageStep.Overview: Overview(page); break;
            case StorageStep.Invitation: Invitation(page); break;
            case StorageStep.Environment: EnvironmentPreflight(page); break;
            case StorageStep.EnvironmentFacts: EnvironmentResults(page, state.Environment); break;
            case StorageStep.FindApps: InstallationPreflight(page); break;
            case StorageStep.InstalledApps: Inventory(page, state.Inventory); break;
            case StorageStep.CurrentUse: CurrentUse(page, session); break;
            case StorageStep.AgentCheck: fields = AgentCheck(page, session, preview, viewFindings, editAgent); break;
            case StorageStep.Review:
                Lead(page, "Review the installation records and the agent’s suggestions. Confirm when you’re ready to save this baseline.");
                Findings(page, state);
                break;
            case StorageStep.Confirmed:
                Lead(page, "Your installation inventory and dated clues are saved on this PC.");
                Note(page, SetupIcon.Info, "Storage Watch monitoring is off", "This is a snapshot of what the checks found.");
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
        return new(page, heading, fields, checkAgain);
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
        Body(page, "Our goal is to limit temporary files, spread work across drives and help them last longer.");

        void Route(string files, string drive)
        {
            var row = new StorageRow(scale.S(7), 5, -scale.S(20), 5) { Margin = Padding.Empty };
            row.Controls.AddRange([IconRow(SetupIcon.Folder, null, files), new StorageGlyph(SetupIcon.Arrow, scale.S(18)),
                IconRow(SetupIcon.Drive, null, drive)]);
            diagram.Controls.Add(row);
        }
    }

    private void DriveCauses(StorageColumn page)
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
        Body(storage, "See where your coding tools are installed and how they got there.");
        Subhead(storage, "Storage Watch is off.");
        Body(storage, "Next, you can start setup or leave it for later.");
        branches.Controls.AddRange([memory, storage]);
        page.Controls.Add(branches);
    }

    private void Invitation(StorageColumn page)
    {
        Lead(page, "The first checks can run while you code. How long they take depends on your PC.");
        Detail(page, SetupIcon.Drive, "First, build a picture of this PC", "Review its drives, file systems and installed coding tools.");
        Detail(page, SetupIcon.Activity, "Later, ongoing monitoring and actions", "Longer checks can wait. We’ll explain them before they run.");
        Note(page, SetupIcon.Info, "Storage Watch stays off.", "These first checks only read existing information.");
    }

    private void EnvironmentPreflight(StorageColumn page)
    {
        Lead(page, "Next, AI Dev Companion will read local Windows drive details, file systems and any existing Linux on Windows records.");
        Detail(page, SetupIcon.List, "Read existing records", "You can leave your apps open during this check. It reads records without searching or indexing files.");
        Note(page, SetupIcon.Info, null, "This beta leaves Hyper-V and VMware virtual machines and containers outside the check.");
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
            Table(page, "Linux on Windows", [("Distribution", 50), ("Type", 23), ("File system", 27)],
                environment.Linux.Select(row => new[] { Known(row.Name), Known(row.Type), Known(row.FileSystem) }));
        else
            Body(page, "No Linux on Windows records were found.");

        Note(page, SetupIcon.Info, null, "Linux storage can share a physical drive with Windows. No Linux system was started.");
        if (environment is null or { Partial: true })
            Body(page, "Some records could not be read. Go Back to check again.");
    }

    private void InstallationPreflight(StorageColumn page)
    {
        Lead(page, "Next, AI Dev Companion checks Windows installation records and known locations for desktop apps and command-line tools.");
        Detail(page, SetupIcon.List, "How apps are identified", "The catalogue matches package names, publishers and files to known tools. You’ll see the install drive and any evidence of how each copy was installed.");
        Detail(page, SetupIcon.Windows, "Your coding apps can stay open", "This local check needs no new permissions. It won’t search entire drives, open projects or start any tools.");
        Note(page, SetupIcon.Info, null, "Some custom or portable installs can be missed.");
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
                ? "Some sources could not be checked. You can check again from Finding your coding apps."
                : "The baseline contains the records available when you ran the check.");
    }

    private void CurrentUse(StorageColumn page, StorageWizardSession session)
    {
        Lead(page, "Include tools you use occasionally or for free. Your answers are optional and are about your use today.");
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
        if (session.State.Inventory is not { Rows.Length: > 0 }) Body(page, "You can continue without answering this step.");
    }

    private AgentFields? AgentCheck(StorageColumn page, StorageWizardSession session, Action preview, Action viewFindings, Action<Action> editAgent)
    {
        Lead(page, "To finish setup, run one check in your own coding agent. It reviews dates and methods for every installation, even when the method is already known.");
        var facts = ActionButton(page, "View current findings");
        facts.Click += (_, _) => viewFindings();
        if (session.State.Findings.Length > 0)
        {
            Note(page, SetupIcon.Check, "Your response is ready to review", "Select Next to review the suggestions and the records they are based on.");
            var discard = ActionButton(page, "Clear agent response");
            discard.Click += (_, _) => session.Consent(false);
            return null;
        }
        var available = EligibleProfiles(session.State).ToArray();
        if (available.Length == 0)
        {
            Note(page, SetupIcon.Info, "No supported agent is selected for current use",
                "The check requires Codex or Claude Code command line marked In use. You can save for later and keep your findings.");
            Body(page, "If you’ve installed a supported coding tool since this check, return to Finding your coding apps and check again.");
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
        Body(page, "You send the request yourself. It can count against your plan usage.");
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
        Section(page, SetupIcon.Clock, "Installation timeline");
        Body(page, "Dates are clues from existing records. They can come from updates, registrations or copies. The first installation date is unknown.");
        if (inventory is not { Rows.Length: > 0 }) return;
        var names = DisplayNames(inventory.Rows);
        string ForRow(Installation row) => $"{names[row.Id]} · {row.Variant}";
        var agent = state.Findings.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var timeline = inventory.Rows.SelectMany(row =>
                row.Evidence.Where(e => e.Date is not null).DefaultIfEmpty().Select(fact => (Row: row, Fact: fact)))
            .OrderBy(entry => entry.Fact is null)
            .ThenBy(entry => entry.Fact?.Date)
            .ThenBy(entry => entry.Row.Id, StringComparer.Ordinal);
        Table(page, "Dated installation evidence", [("Date", 20), ("Installation", 27), ("Local evidence", 31), ("Agent review", 22)],
            timeline.Select(entry =>
            {
                var clue = entry.Fact;
                agent.TryGetValue(entry.Row.Id, out var suggestion);
                string review = suggestion is null ? "Awaiting review" : suggestion.Date is null ? "Unknown" :
                    clue is not null && suggestion.Date == clue.Date && suggestion.Basis == clue.Kind ? "Agent cited this clue" : "";
                return new[] { clue?.Date?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "Undated",
                    ForRow(entry.Row), Basis(clue?.Kind), review };
            }));
        if (agent.Count > 0)
        {
            Section(page, SetupIcon.List, "Agent’s method review");
            Table(page, "Agent installation method review", [("Installation", 34), ("Suggested method", 30), ("Agent left open", 36)],
                inventory.Rows.Where(row => agent.ContainsKey(row.Id)).Select(row =>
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
