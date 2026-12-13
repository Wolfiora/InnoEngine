using System;

namespace Inno.Core.Jobs;

/// <summary>
/// Describes observed operating system usage independently of Jobs concurrency limits.
/// </summary>
/// <param name="processes">
/// Entry and attached child count at the start of sampling.
/// </param>
/// <param name="unavailable">
/// Number of those processes omitted from the usage totals.
/// </param>
/// <param name="threads">
/// Total live operating system threads across sampled processes.
/// </param>
/// <param name="residentBytes">
/// Summed working sets, including shared pages in each process that maps them.
/// </param>
/// <param name="cpuTime">
/// Cumulative CPU time of the sampled live processes. The sum may decrease when a child exits.
/// </param>
/// <param name="pending">
/// Number of child launches waiting for admission or still starting.
/// </param>
public readonly record struct JobProcessStatistics(
    int processes,
    int unavailable,
    int threads,
    long residentBytes,
    TimeSpan cpuTime,
    int pending
);
