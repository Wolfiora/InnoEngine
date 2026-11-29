namespace Inno.Editor.Interactions;

[EditorAction(
    "editor/close-panel",
    description = "Closes the named Editor panel."
)]
internal sealed class ClosePanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<string> context)
        => context.interactions.TryGetPanelState(context.argument, out _)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("This host does not provide the requested panel.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.ClosePanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
