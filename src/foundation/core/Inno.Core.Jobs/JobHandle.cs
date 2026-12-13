using System;

namespace Inno.Core.Jobs;

/// <summary>
/// Identifies one slot in one scheduler domain and frame without retaining the scheduler or its callbacks.
/// </summary>
public readonly struct JobHandle
{
    internal JobHandle(
        Guid domainID,
        int index,
        long version
    ) {
        this.domainID = domainID;
        this.index = index;
        this.version = version;
    }

    /// <summary>
    /// Gets a value indicating whether a scheduler issued this handle. The issuing frame may already have ended.
    /// </summary>
    public bool isValid => domainID != Guid.Empty && index >= 0 && version > 0;

    internal Guid domainID { get; }
    internal int index { get; }
    internal long version { get; }
}
