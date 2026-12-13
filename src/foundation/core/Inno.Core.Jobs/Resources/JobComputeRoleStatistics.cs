namespace Inno.Core.Jobs;

/// <summary>
/// Reports a single role's contribution to the shared compute allowance.
/// </summary>
/// <param name="role">
/// The lane or protocol role name.
/// </param>
/// <param name="capacity">
/// The largest grant available to this role under the current policy.
/// </param>
/// <param name="inUse">
/// The number of units already charged to this role.
/// </param>
/// <param name="peak">
/// The largest number of units charged concurrently since process startup.
/// </param>
/// <param name="queued">
/// The number of requests awaiting dispatch.
/// </param>
/// <param name="rejected">
/// The cumulative number of requests denied by admission limits.
/// </param>
/// <param name="waitReason">
/// The current dispatch constraint, or an empty string when no work is queued.
/// </param>
public readonly record struct JobComputeRoleStatistics(
    string role,
    int capacity,
    int inUse,
    int peak,
    int queued,
    long rejected,
    string waitReason
);
