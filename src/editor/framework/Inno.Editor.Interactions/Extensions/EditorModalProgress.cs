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
public readonly record struct EditorModalProgress(
    long operationID,
    string status,
    float fraction,
    bool canCancel
);
