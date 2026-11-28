using Inno.Editor.Interactions;

namespace Inno.Editor.Workbench;

[EditorAction(GlobalInteractionIDs.C_CLEAR_SELECTION)]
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
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
