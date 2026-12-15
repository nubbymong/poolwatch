namespace PoolWatch.Core.Storage.Preparation;

public enum DirectoryReadState { Complete, Skipped, Failed, Stopped }

public enum ReasonCode
{
    None, Denied, Vanished, Locked, InvalidParameter, MoreData, Network, DeviceError, Offline, Unknown, ReparsePoint
}

public readonly record struct DirectoryReadResult(DirectoryReadState State, ReasonCode Reason = ReasonCode.None,
    int Win32Error = 0, uint ReparseTag = 0, bool UsedFallback = false, string? ExceptionType = null);
