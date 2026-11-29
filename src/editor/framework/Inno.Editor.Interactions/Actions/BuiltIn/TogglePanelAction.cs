namespace Inno.Editor.Interactions;

[EditorAction(EditorBuiltInInteractionIDs.C_TOGGLE_PANEL)]
internal sealed class TogglePanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionState(context.argument, toggle: true);

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.TogglePanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
