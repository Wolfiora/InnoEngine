namespace Inno.Editor.Interactions;

[EditorAction("editor/open-panel")]
internal sealed class OpenPanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<string> context)
        => context.interactions.TryGetPanelState(context.argument, out _)
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "This host does not provide the requested panel.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.OpenPanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
