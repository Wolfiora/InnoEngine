namespace Inno.Editor.Interactions;

/// <summary>
/// Describes a blocking progress window whose operation and cancellation are owned by an Editor feature.
/// </summary>
public abstract class EditorProgressModal : EditorModal
{
    /// <inheritdoc/>
    public sealed override bool allowScrolling => false;

    /// <summary>
    /// Captures the status and cancellation policy of the current operation.
    /// </summary>
    public abstract EditorModalProgress progress { get; }

    /// <summary>
    /// Requests cancellation of the operation shown by the presentation.
    /// </summary>
    /// <param name="operationID">
    /// The displayed operation identity. The owner rejects stale identities.
    /// </param>
    public abstract void Cancel(long operationID);

    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context) {}
}
