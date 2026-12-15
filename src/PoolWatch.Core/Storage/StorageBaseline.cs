using System.Text.Json.Serialization;

namespace PoolWatch.Core.Storage;

// Confirmed is retained for saved evidence and grants. Local discovery only produces Unknown or Likely.
public enum MethodEvidence { Unknown, Likely, Confirmed }

public sealed record StorageEnvironment(DriveFact[] Drives, LinuxFact[] Linux, bool Partial)
{
    [JsonIgnore] public StorageKnowledge? Knowledge { get; init; }
    [JsonIgnore] public string? VerifiedWindowsDrive { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ObservationRevision { get; init; }
}
public sealed record DriveFact(string Drive, string Label, string FileSystem);
public sealed record LinuxFact(string Name, string Type, string FileSystem);
public sealed record InstallationInventory(Installation[] Rows, bool Partial)
{
    [JsonIgnore] public StorageKnowledge? Knowledge { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ObservationRevision { get; init; }
}
public sealed record Installation(string Id, string VariantId, string Product, string Variant, string Method, string Drive,
    MethodEvidence Confidence, TimelineFact[] Evidence);
public sealed record TimelineFact(string Kind, DateOnly? Date);

public enum StorageStep
{
    // Checkpoints store these numbers.
    Welcome = 0,
    Purpose = 1,
    DriveProblem = 2,
    DriveActivity = 3,
    Causes = 4,
    Overview = 5,
    Invitation = 6,
    Environment = 7,
    EnvironmentFacts = 8,
    FindApps = 9,
    InstalledApps = 10,
    CurrentUse = 11,
    AgentCheck = 12,
    Review = 13,
    Confirmed = 14
}

public enum ToolUse { Unanswered, InUse, NotInUse, Unsure }
public enum AgentChoice { None, Codex, ClaudeCode }

public sealed record StorageBaseline
{
    [JsonRequired] public StorageStep Step { get; init; } = StorageStep.Welcome;
    // Null is a beta 2 checkpoint without recorded visits. An empty trail marks the start of a beta 3 route.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public StorageStep[]? Trail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SupersededStorageReview? SupersededReview { get; init; }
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

public sealed record StorageReviewGrant(StorageAgentRecommendation Profile, StorageEvidenceGuide[] EvidenceGuide)
{
    // Beta 2 omitted this property. Keep its serialized fingerprint input byte-for-byte compatible.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ProtocolVersion { get; init; }
}

// Date and Gap are only read for previously accepted beta 2 results.
public sealed record AgentFinding(string Id, string Method, DateOnly? Date, string Basis, string? Gap);

public enum StorageReviewChange { UsageChanged, EnvironmentRechecked, InventoryRechecked }

/// <summary>A bounded previous answer from a different set of inputs. It carries no permission to use a plan.</summary>
public sealed record SupersededStorageReview(string RequestId, string InputFingerprint, AgentChoice Agent,
    InstallationInventory Inventory, AgentFinding[] Findings, StorageReviewChange Reason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int ProtocolVersion { get; init; }
}
