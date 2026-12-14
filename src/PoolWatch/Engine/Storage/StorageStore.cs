using PoolWatch.Core.Storage;

namespace PoolWatch.Engine.Storage;

internal interface IStorageStore
{
    StorageBaseline Load();
    bool Save(StorageBaseline state);
}

internal sealed class StorageStore : IStorageStore
{
    internal const string FileName = "storage-baseline.json";

    public StorageStore(AppPaths paths) { }

    public StorageBaseline Load() => new();

    public bool Save(StorageBaseline state) => false;
}
