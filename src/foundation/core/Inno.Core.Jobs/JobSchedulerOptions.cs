using System;

namespace Inno.Core.Jobs;

/// <summary>
/// Defines frame admission, main-thread queue limits and worker count for one isolated <see cref="JobScheduler"/>.
/// </summary>
public readonly struct JobSchedulerOptions
{
    private const int DEFAULT_MAX_WORKER_THREADS = 64;

    /// <summary>
    /// Gets the maximum number of shared workers eligible to execute this domain, clamped to 1 through 64 for positive values.
    /// Zero selects <c>max(1, Environment.ProcessorCount - 1)</c>, also capped at 64.
    /// Single-thread execution does not create workers or consume this setting.
    /// </summary>
    public int workerCount { get; init; }

    /// <summary>
    /// Gets the maximum accepted jobs per frame; zero selects 65536.
    /// </summary>
    public int maxFrameJobs { get; init; }

    /// <summary>
    /// Gets main-thread callback capacity; zero selects 65536.
    /// </summary>
    public int mainThreadCapacity { get; init; }

    /// <summary>
    /// Gets the maximum callbacks attempted per drain; zero selects 4096.
    /// </summary>
    public int mainThreadDrainBudget { get; init; }

    /// <summary>
    /// Gets the largest number of parallel range batches to execute inline on submission in worker mode.
    /// Zero queues all batches. Admission limits and failure reporting also apply to inline batches.
    /// </summary>
    public int inlineBatchThreshold { get; init; }

    internal int ResolveFrameCapacity() => ResolvePositive(maxFrameJobs, 65_536);

    internal MainThreadWorkQueue CreateMainThreadQueue()
        => new(ResolvePositive(mainThreadCapacity, 65_536), ResolvePositive(mainThreadDrainBudget, 4096));

    internal int ResolveWorkerCount()
    {
        if (workerCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), "workerCount cannot be negative.");
        }

        if (workerCount == 0)
        {
            int cpuCount = Environment.ProcessorCount;
            int resolved = cpuCount > 1 ? cpuCount - 1 : 1;
            return Math.Clamp(resolved, 1, DEFAULT_MAX_WORKER_THREADS);
        }

        return Math.Clamp(workerCount, 1, DEFAULT_MAX_WORKER_THREADS);
    }

    private static int ResolvePositive(
        int value,
        int defaultValue
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value == 0 ? defaultValue : value;
    }
}
