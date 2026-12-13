using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Controls cleanup of rebuildable asset database data.
/// </summary>
public readonly struct AssetCacheOptions
{
    /// <summary>
    /// Creates the default cache policy.
    /// </summary>
    public AssetCacheOptions()
    {
        this.maximumSizeBytes = 4L * 1024 * 1024 * 1024;
        this.garbageCollectionGracePeriod = TimeSpan.FromDays(7);
    }

    /// <summary>
    /// Gets the maximum artifact cache size in bytes, or zero for no size limit.
    /// </summary>
    public long maximumSizeBytes { get; init; }

    /// <summary>
    /// Gets the minimum age of an unreachable artifact before it can be collected.
    /// </summary>
    public TimeSpan garbageCollectionGracePeriod { get; init; }
}
