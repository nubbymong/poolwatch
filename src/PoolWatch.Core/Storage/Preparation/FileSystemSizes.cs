namespace PoolWatch.Core.Storage.Preparation;

public static class FileSystemSizes
{
    public static long? Observed(PreparationVolumeFact volume, long logical, long allocation)
    {
        if (logical < 0 || allocation < 0) return null;
        if (volume.Sizing == PreparationVolumeSizing.LogicalLength) return logical;
        if (volume.Sizing != PreparationVolumeSizing.AllocationEstimate || volume.ClusterBytes is not > 0) return null;

        long cluster = volume.ClusterBytes.Value;
        if (allocation != 0) return allocation >= logical && allocation % cluster == 0 ? allocation : null;
        long remainder = logical % cluster;
        if (remainder == 0) return logical;
        long padding = cluster - remainder;
        return logical <= long.MaxValue - padding ? logical + padding : null;
    }
}
