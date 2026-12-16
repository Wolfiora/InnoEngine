namespace Inno.Editor.Interactions;

[EditorAction(EditorBuiltInInteractionIDs.SELECT, description = "Replaces the Editor selection with the targets.")]
internal sealed class SelectEditorTargetAction : EditorAction<object>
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
    protected override EditorActionResult Execute(EditorActionContext<object> context)
    {
        if (context.target is EditorObjectReference reference)
        {
            return context.interactions.TrySetSelection([reference], reference)
                   ? EditorActionResult.Success()
                   : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The selected target has retired.");
        }
        context.interactions.SetSelection(context.target);
        return EditorActionResult.Success();
    }
}
