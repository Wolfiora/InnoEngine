namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.C_CLEAR_SELECTION,
    description = "Clears the current Editor selection."
)]
internal sealed class ClearEditorSelectionAction : EditorAction
{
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
    {
        context.interactions.SetSelection(null);
        return EditorActionResult.Success();
    }
}
