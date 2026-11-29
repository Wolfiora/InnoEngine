namespace Inno.Editor.Interactions;

[EditorAction(
    "editor/open-panel",
    description = "Opens the named Editor panel."
)]
internal sealed class OpenPanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionAvailability(context.argument);

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionPresentation(context.argument, toggle: false);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.OpenPanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
