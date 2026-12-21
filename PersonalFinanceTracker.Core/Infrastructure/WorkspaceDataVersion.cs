using System.Threading;

namespace PersonalFinanceTracker.Core.Infrastructure;

/// <summary>
/// Lightweight monotonic dirty-flag counter used to skip redundant full SQLite tab reloads
/// when switching between UI modules without intervening data mutations.
/// </summary>
internal sealed class WorkspaceDataVersion
{
    private long _version = 1;

    internal event Action<long>? VersionChanged;

    internal long CurrentVersion => Interlocked.Read(ref _version);

    internal long MarkDirty(string? reason = null)
    {
        var next = Interlocked.Increment(ref _version);
        VersionChanged?.Invoke(next);
        return next;
    }

    internal bool IsStale(long loadedVersion) => loadedVersion != CurrentVersion;
}
