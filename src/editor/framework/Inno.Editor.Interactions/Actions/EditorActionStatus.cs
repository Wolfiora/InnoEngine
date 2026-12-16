namespace Inno.Editor.Interactions;

/// <summary>
/// Classifies an editor operation independently of its visual presentation.
/// </summary>
public enum EditorActionStatus
{
    /// <summary>
    /// The requested operation completed successfully.
    /// </summary>
    Succeeded,
    /// <summary>
    /// The operation owns work that has not yet completed.
    /// </summary>
    Running,
    /// <summary>
    /// The current generation does not declare the requested action.
    /// </summary>
    NotFound,
    /// <summary>
    /// The request does not satisfy the action's parameter contract.
    /// </summary>
    InvalidArguments,
    /// <summary>
    /// The explicit target no longer resolves in its owning workspace.
    /// </summary>
    TargetUnavailable,
    /// <summary>
    /// The operation is currently blocked by a domain condition.
    /// </summary>
    Unavailable,
    /// <summary>
    /// Competing implementations or edits prevent an unambiguous operation.
    /// </summary>
    Conflict,
    /// <summary>
    /// The operation was canceled before committing its requested result.
    /// </summary>
    Canceled,
    /// <summary>
    /// The operation failed; its diagnostic describes the failing phase.
    /// </summary>
    Failed,
    /// <summary>
    /// The addressed authority declined the operation without applying it.
    /// </summary>
    Rejected,
    /// <summary>
    /// The addressed authority did not confirm whether the operation committed.
    /// </summary>
    OutcomeUnknown,
    /// <summary>
    /// The addressed authority reported an execution fault.
    /// </summary>
    Fault
}
