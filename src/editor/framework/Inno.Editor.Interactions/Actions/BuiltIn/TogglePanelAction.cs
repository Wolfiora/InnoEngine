namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.TOGGLE_PANEL,
    presentationOnly = true,
    description = "Opens the named Editor panel when closed, or closes it when open."
)]
internal sealed class TogglePanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionAvailability(context.argument);

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionPresentation(context.argument, toggle: true);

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
