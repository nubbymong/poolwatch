using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>Short CI UI runs show the approved synthetic snapshot. They never open the real discovery or checkpoint.</summary>
internal static class StorageWatchSmoke
{
    public static async Task Capture(Action<Form, string> shot)
    {
        using (var welcome = new StorageWatchForm(new StorageWizardSession(new Example(), new Checkpoint(), upgrade: false)))
        {
            welcome.Show();
            shot(welcome, "11-storage-00-clean-welcome.png");
            welcome.Close();
        }

        var example = new Example();
        using var session = new StorageWizardSession(example, new Checkpoint(), upgrade: true);
        using var form = new StorageWatchForm(session, updates: new ExampleUpdates(example.Revision), knowledgeRevision: example.Revision);
        form.Show();
        foreach (var step in Enum.GetValues<StorageStep>())
        {
            if (session.State.Step != step)
                throw new InvalidOperationException($"Storage Watch smoke expected {step}. {session.Error}");
            if (step == StorageStep.CurrentUse)
            {
                Answer("v04", ToolUse.InUse);
                Answer("v06", ToolUse.InUse);
                Answer("v05", ToolUse.NotInUse);
            }
            if (step == StorageStep.AgentCheck)
            {
                session.SelectAgent(AgentChoice.Codex);
                session.Consent(true);
            }

            TakeShot(form, ScreenshotName(step), shot);

            if (step == StorageStep.Welcome)
                session.OpenDetails();
            else if (step == StorageStep.CurrentUse)
            {
                await CaptureLocal(example, session.State, shot);
                session.OpenAgentReview();
            }
            else if (step == StorageStep.AgentCheck)
            {
                using var preview = form.PreviewWindow() ?? throw new InvalidOperationException("The example has no agent request.");
                preview.Show(form);
                shot(preview, "11-storage-13-request-preview.png");
                preview.Close();
                await session.NextAsync(Reply(session.State.RequestId));
            }
            else if (step != StorageStep.Confirmed)
                await session.NextAsync();
        }
        form.Close();

        void Answer(string id, ToolUse use)
        {
            form.Controls.Find(id, searchAllChildren: true).OfType<ComboBox>().Single().SelectedIndex = (int)use;
            if (session.State.Usage.GetValueOrDefault(id) != use)
                throw new InvalidOperationException("The current-use choice did not reach the Storage Watch session.");
        }
    }

    internal static string ScreenshotName(StorageStep step)
    {
        string name = step switch
        {
            StorageStep.DriveProblem => "memory",
            StorageStep.DriveActivity => "drives",
            _ => step.ToString().ToLowerInvariant(),
        };
        return $"11-storage-{(int)step + 1:00}-{name}.png";
    }

    private static async Task CaptureLocal(Example example, StorageBaseline starting, Action<Form, string> shot)
    {
        using var local = new StorageWizardSession(example, new Checkpoint(starting), upgrade: true);
        using var form = new StorageWatchForm(local, updates: new ExampleUpdates(example.Revision), knowledgeRevision: example.Revision);
        await local.NextAsync();
        if (local.State.Step != StorageStep.Review || local.State.PlanConfirmed)
            throw new InvalidOperationException($"Storage Watch smoke expected local review. {local.Error}");
        form.Show();
        TakeShot(form, "11-storage-local-review.png", shot);
        await local.NextAsync();
        if (local.State.Step != StorageStep.Confirmed || local.State.PlanConfirmed)
            throw new InvalidOperationException($"Storage Watch smoke expected local confirmation. {local.Error}");
        TakeShot(form, "11-storage-local-confirmed.png", shot);
        form.Close();
    }

    private static void TakeShot(StorageWatchForm form, string file, Action<Form, string> shot)
    {
        var problems = form.LayoutProblems();
        if (problems.Count > 0) throw new InvalidOperationException($"Storage Watch smoke {file}: {string.Join(" | ", problems)}");
        shot(form, file);
    }

    private static string Reply(string id) => $$"""
        {
          "requestId": "{{id}}",
          "findings": [
            {"id":"i001","method":"Unknown","date":"2025-05-12","basis":"PackageDate","gap":"Method"},
            {"id":"i002","method":"npm","date":"2025-05-18","basis":"TargetCreated","gap":"None"},
            {"id":"i003","method":"Unknown","date":null,"basis":"None","gap":"MethodAndDate"},
            {"id":"i004","method":"npm","date":"2025-03-11","basis":"TargetCreated","gap":"None"},
            {"id":"i005","method":"Unknown","date":null,"basis":"None","gap":"MethodAndDate"},
            {"id":"i006","method":"Unknown","date":"2025-10-12","basis":"RegistrationDate","gap":"Method"}
          ]
        }
        """;

    private sealed class Example : IStorageDiscovery
    {
        private readonly StorageInstallationCatalogue _catalogue = StorageInstallationCatalogue.LoadDeployed(new StorageDiscoveryBudget(default))
            ?? throw new InvalidOperationException("The Storage Watch example needs the installed catalogue.");

        public string Revision => _catalogue.Revision;

        public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token) => Task.FromResult(new StorageEnvironment(
            [new("C:", "Windows", "NTFS"), new("D:", "Development", "ReFS"), new("E:", "Shared", "exFAT")],
            [new("Ubuntu", "WSL 2", "Unknown")], Partial: false) { Knowledge = _catalogue.Knowledge });

        public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token) => Task.FromResult(new InstallationInventory(
        [
            new("i001", "v01", "ChatGPT", "Desktop app", "Unknown", "C:", MethodEvidence.Unknown,
                [new("WindowsPackage", null), new("PackageDate", new DateOnly(2025, 5, 12))]),
            new("i002", "v04", "Codex", "Command line", "npm", "D:", MethodEvidence.Likely,
                [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 5, 18))]),
            new("i003", "v05", "Claude", "Desktop app", "Unknown", "C:", MethodEvidence.Unknown,
                [new("WindowsPackage", null), new("PackageDate", new DateOnly(2025, 6, 13))]),
            new("i004", "v06", "Claude Code", "Command line", "npm", "C:", MethodEvidence.Likely,
                [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 3, 11))]),
            new("i005", "v07", "GitHub Copilot", "Command line", "Unknown", "D:", MethodEvidence.Unknown, []),
            new("i006", "v12", "Antigravity", "IDE", "Unknown", "C:", MethodEvidence.Unknown,
                [new("WindowsEntry", null), new("RegistrationDate", new DateOnly(2025, 10, 12))]),
        ], Partial: false) { Knowledge = _catalogue.Knowledge });
    }

    private sealed class ExampleUpdates(string revision) : IStorageCatalogueUpdates
    {
        public Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop) =>
            Task.FromResult(new StorageCatalogueUpdateResult(StorageCatalogueUpdateOutcome.Current, revision));
    }

    private sealed class Checkpoint(StorageBaseline? initial = null) : IStorageStore
    {
        private StorageBaseline _saved = initial ?? new StorageBaseline();
        public StorageBaseline Load() => _saved;
        public bool Save(StorageBaseline state)
        {
            if (!StorageReview.IsValid(state)) return false;
            _saved = state;
            return true;
        }
    }
}
