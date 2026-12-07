using Inno.Core.Input;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.C_REDO,
    priority: 1000,
    description = "Redoes the most recently undone History entry."
)]
[EditorMenu(EditorBuiltInInteractionIDs.C_REDO, EditorBuiltInInteractionIDs.C_MAIN_MENU_AREA, "Edit/Redo", order: 110)]
[EditorShortcut(EditorBuiltInInteractionIDs.C_REDO, KeyCode.Z, KeyModifier.Shift, primary: true)]
[EditorShortcut(EditorBuiltInInteractionIDs.C_REDO, KeyCode.Y, primary: true)]
internal sealed class RedoEditorAction : EditorAction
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
        => context.history.canRedo
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable(context.history.redoUnavailableReason ?? "There is no change to redo.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => new(displayName: context.history.redoName is { } name ? $"Redo {name}" : "Redo");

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
