namespace Inno.Editor.Interactions;

/// <summary>
/// Captures one operation's presentation state.
/// </summary>
/// <param name="operationID">
/// The operation identity within the modal owner.
/// </param>
/// <param name="status">
/// The stage to display.
/// </param>
/// <param name="fraction">
/// The completed fraction of the operation.
/// </param>
/// <param name="canCancel">
/// Whether this operation currently accepts cancellation.
/// </param>
/// <param name="title">
/// An optional stage title that overrides the modal title for the current snapshot.
/// </param>
public readonly record struct EditorModalProgress(
    long operationID,
    string status,
    float fraction,
    bool canCancel,
    string? title = null
);
