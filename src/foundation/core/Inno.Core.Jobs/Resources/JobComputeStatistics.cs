using System.Collections.Generic;

namespace Inno.Core.Jobs;

/// <summary>
/// Describes worker and child compute grants at one instant across all Jobs load contexts.
/// Foreground helpers and the independent shutdown lane consume no worker grants.
/// </summary>
/// <param name="capacity">
/// The current allowance. A reduction drains existing grants before admitting more work.
/// </param>
/// <param name="inUse">
/// The total units currently granted.
/// </param>
/// <param name="peak">
/// The largest simultaneous grant total since process startup.
/// </param>
/// <param name="queued">
/// The number of ready frame jobs and waiting compute requests.
/// </param>
/// <param name="rejected">
/// The cumulative number of operations refused at admission.
/// </param>
/// <param name="isPlaying">
/// Whether admission reserves room for frame execution when multiple units are available.
/// </param>
/// <param name="roles">
/// The contribution of each role, including previously active child roles.
/// </param>
public sealed record JobComputeStatistics(
    int capacity,
    int inUse,
    int peak,
    int queued,
    long rejected,
    bool isPlaying,
    IReadOnlyList<JobComputeRoleStatistics> roles
);
