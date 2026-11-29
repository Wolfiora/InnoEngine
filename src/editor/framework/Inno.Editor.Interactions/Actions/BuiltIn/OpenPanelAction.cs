namespace Inno.Editor.Interactions;

[EditorAction("editor/open-panel")]
internal sealed class OpenPanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<string> context)
        => context.interactions.GetPanelActionState(context.argument, toggle: false);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.OpenPanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
