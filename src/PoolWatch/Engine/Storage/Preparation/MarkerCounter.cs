namespace PoolWatch.Engine.Storage.Preparation;

internal static class MarkerCounter
{
    public static bool IsMarker(ReadOnlySpan<char> name) => name.Equals(".git", StringComparison.OrdinalIgnoreCase);
}
