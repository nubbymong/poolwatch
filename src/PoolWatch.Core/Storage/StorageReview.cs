namespace PoolWatch.Core.Storage;

public static class StorageReview
{
    public static bool Eligible(StorageBaseline state, AgentChoice agent) => false;

    public static StorageBaseline SetUse(StorageBaseline state, string variantId, ToolUse use) => state;

    public static StorageBaseline SelectAgent(StorageBaseline state, AgentChoice agent) => state;

    public static StorageBaseline Consent(StorageBaseline state, bool confirmed) => state;

    public static string BuildPrompt(StorageBaseline state) => "";

    public static bool TryRead(StorageBaseline state, string json, out AgentFinding[] findings, out string error)
    {
        findings = [];
        error = "There is no review request.";
        return false;
    }

    public static StorageBaseline Confirm(StorageBaseline state, DateTime utcNow) => state;
}
