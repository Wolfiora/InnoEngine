namespace Inno.Scripting.Reload;

/// <summary>
/// Reports worker admission for one role within a project.
/// </summary>
/// <param name="role">
/// The name of the role that requested these worker slots.
/// </param>
/// <param name="capacity">
/// The per-role slot limit, subject to the shared project limit.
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
/// <param name="waitReason">
/// The capacity constraint on the next request, or an empty string when the queue is empty.
/// </param>
public readonly record struct ScriptWorkerRoleStatistics(
    string role,
    int capacity,
    int inUse,
    int peak,
    int queued,
    long rejected,
    string waitReason
);
