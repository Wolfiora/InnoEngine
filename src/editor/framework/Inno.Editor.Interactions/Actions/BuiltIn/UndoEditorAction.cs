using Inno.Core.Input;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.C_UNDO,
    priority: 1000,
    description = "Undoes the most recent History entry."
)]
[EditorMenu(EditorBuiltInInteractionIDs.C_UNDO, EditorBuiltInInteractionIDs.C_MAIN_MENU_AREA, "Edit/Undo", order: 100)]
[EditorShortcut(EditorBuiltInInteractionIDs.C_UNDO, KeyCode.Z, primary: true)]
internal sealed class UndoEditorAction : EditorAction
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The current execution availability and its explicit refusal reason.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => context.history.canUndo
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable(context.history.undoUnavailableReason ?? "There is no change to undo.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => new(displayName: context.history.undoName is { } name ? $"Undo {name}" : "Undo");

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
        => EditorActionResult.FromHistory(context.history.Undo());
}
