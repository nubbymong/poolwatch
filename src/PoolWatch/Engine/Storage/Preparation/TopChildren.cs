namespace PoolWatch.Engine.Storage.Preparation;

internal static class TopChildren
{
    public static void Order(List<Sizer.Node> children) => children.Sort(Compare);

    private static int Compare(Sizer.Node left, Sizer.Node right)
    {
        int bytes = right.DirectBytes.CompareTo(left.DirectBytes);
        if (bytes != 0) return bytes;
        int entries = right.DirectEntries.CompareTo(left.DirectEntries);
        return entries != 0 ? entries : string.CompareOrdinal(left.Path, right.Path);
    }
}
