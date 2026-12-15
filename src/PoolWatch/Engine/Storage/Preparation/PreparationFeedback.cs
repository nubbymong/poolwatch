using System.ComponentModel;
using System.Text;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal static class PreparationFeedback
{
    /// <summary>Only the reviewed projection can be written, to a new file in protected app data.</summary>
    public static string? Save(AppPaths paths, FeedbackBundle preview)
    {
        try
        {
            string name = $"storage-feedback-{Guid.NewGuid():N}.json";
            string file = paths.Guard.CheckReal(Path.Combine(paths.DataRoot, name));
            byte[] text = Encoding.UTF8.GetBytes(preview.Text);
            using var stream = NoWaitOpen.Open(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(text);
            stream.Flush(flushToDisk: true);
            return file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or
            InvalidOperationException or ArgumentException or NotSupportedException) { return null; }
    }
}
