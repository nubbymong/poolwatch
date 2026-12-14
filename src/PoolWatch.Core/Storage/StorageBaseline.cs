namespace PoolWatch.Core.Storage;

public enum MethodEvidence { Unknown, Likely, Confirmed }

public sealed record StorageEnvironment(DriveFact[] Drives, LinuxFact[] Linux, bool Partial);
public sealed record DriveFact(string Drive, string Label, string FileSystem);
public sealed record LinuxFact(string Name, string Type, string FileSystem);
public sealed record InstallationInventory(Installation[] Rows, bool Partial);
public sealed record Installation(string Id, string VariantId, string Product, string Variant, string Method, string Drive,
    MethodEvidence Confidence, TimelineFact[] Evidence);
public sealed record TimelineFact(string Kind, DateOnly? Date);

public enum StorageStep
{
    Welcome,
    Purpose,
    Memory,
    Drives,
    Causes,
    Overview,
    Invitation,
    Environment,
    EnvironmentFacts,
    FindApps,
    InstalledApps,
    CurrentUse,
    AgentCheck,
    Review,
    Confirmed
}

public enum ToolUse { Unanswered, InUse, NotInUse, Unsure }
public enum AgentChoice { None, Codex, ClaudeCode }

public sealed record StorageBaseline
{
    public StorageStep Step { get; init; } = StorageStep.Welcome;
    public StorageEnvironment? Environment { get; init; }
    public InstallationInventory? Inventory { get; init; }
    public Dictionary<string, ToolUse> Usage { get; init; } = new(StringComparer.Ordinal);
    public AgentChoice Agent { get; init; }
    public bool PlanConfirmed { get; init; }
    public string RequestId { get; init; } = "";
    public string RequestFingerprint { get; init; } = "";
    public AgentFinding[] Findings { get; init; } = [];
    public DateTime? ConfirmedUtc { get; init; }
}

public sealed record AgentFinding(string Id, string Method, DateOnly? Date, string Basis, string Gap);
