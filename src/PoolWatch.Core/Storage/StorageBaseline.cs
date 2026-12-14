using System.Text.Json.Serialization;

namespace PoolWatch.Core.Storage;

public enum MethodEvidence { Unknown, Likely, Confirmed }

public sealed record StorageEnvironment(DriveFact[] Drives, LinuxFact[] Linux, bool Partial)
{
    [JsonIgnore] public StorageKnowledge? Knowledge { get; init; }
}
public sealed record DriveFact(string Drive, string Label, string FileSystem);
public sealed record LinuxFact(string Name, string Type, string FileSystem);
public sealed record InstallationInventory(Installation[] Rows, bool Partial)
{
    [JsonIgnore] public StorageKnowledge? Knowledge { get; init; }
}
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
    [JsonRequired] public StorageStep Step { get; init; } = StorageStep.Welcome;
    [JsonRequired] public StorageEnvironment? Environment { get; init; }
    [JsonRequired] public InstallationInventory? Inventory { get; init; }
    [JsonRequired] public Dictionary<string, ToolUse> Usage { get; init; } = new(StringComparer.Ordinal);
    [JsonRequired] public AgentChoice Agent { get; init; }
    [JsonRequired] public bool PlanConfirmed { get; init; }
    [JsonRequired] public string RequestId { get; init; } = "";
    [JsonRequired] public string RequestFingerprint { get; init; } = "";
    public string PreviewedRequestId { get; init; } = "";
    public StorageReviewGrant? ReviewGrant { get; init; }
    [JsonRequired] public AgentFinding[] Findings { get; init; } = [];
    [JsonRequired] public DateTime? ConfirmedUtc { get; init; }
}

public sealed record StorageReviewGrant(StorageAgentRecommendation Profile, StorageEvidenceGuide[] EvidenceGuide);

public sealed record AgentFinding(string Id, string Method, DateOnly? Date, string Basis, string Gap);
