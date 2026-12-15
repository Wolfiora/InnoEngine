namespace Inno.Editor.Scene;

/// <summary>
/// Reports the outcome from the addressed scene world, independently of Editor Action routing.
/// </summary>
public enum SceneEditStatus
{
    /// <summary>
    /// Success has not been established; inspect the request before retrying.
    /// </summary>
    OutcomeUnknown,
    /// <summary>
    /// The addressed world committed the edit.
    /// </summary>
    Applied,
    /// <summary>
    /// The state already matched the submitted edit.
    /// </summary>
    NoChange,
    /// <summary>
    /// The operation or current world policy does not permit the request.
    /// </summary>
    Rejected,
    /// <summary>
    /// The edit's expected name or hierarchy no longer matches.
    /// </summary>
    Conflict,
    /// <summary>
    /// The exact target no longer exists in the addressed world.
    /// </summary>
    TargetUnavailable,
    /// <summary>
    /// Cancellation prevented admission.
    /// </summary>
    Canceled,
    /// <summary>
    /// The world could not complete the operation.
    /// </summary>
    Fault
}
