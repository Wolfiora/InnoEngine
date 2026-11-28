namespace Inno.Editor.Interactions;

[EditorAction(EditorBuiltInInteractionIDs.C_REDO, priority: 1000)]
internal sealed class RedoEditorAction : EditorAction
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionState Query(EditorActionContext context)
        => new(
            isVisible: true,
            isEnabled: context.history.canRedo,
            displayName: context.history.redoName is { } name ? $"Redo {name}" : "Redo",
            unavailableReason: context.history.redoUnavailableReason
        );

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.FromHistory(context.history.Redo());
}
