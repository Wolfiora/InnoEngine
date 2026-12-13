namespace Inno.Scripting.Reload;

/// <summary>
/// Reports project worker admission and its breakdown by role.
/// </summary>
/// <param name="capacity">
/// The project limit across both roles, including the shared replacement.
/// </param>
/// <param name="inUse">
/// The number of granted slots, including workers awaiting confirmed exit.
/// </param>
/// <param name="peak">
/// The highest simultaneous slot use since the budget was created.
/// </param>
/// <param name="queued">
/// The number of requests waiting for role or shared replacement capacity.
/// </param>
/// <param name="rejected">
/// The cumulative number of reservations canceled or timed out before admission.
/// </param>
/// <param name="authoring">
/// The Authoring role at the same instant.
/// </param>
/// <param name="execution">
/// The Execution role at the same instant.
/// </param>
public sealed record ScriptWorkerBudgetStatistics(
    int capacity,
    int inUse,
    int peak,
    int queued,
    long rejected,
    ScriptWorkerRoleStatistics authoring,
    ScriptWorkerRoleStatistics execution
);
