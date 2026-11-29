namespace Inno.Editor.Interactions;

[EditorAction("editor/close-panel")]
internal sealed class ClosePanelAction : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<string> context)
        => context.interactions.TryGetPanelState(context.argument, out _)
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "This host does not provide the requested panel.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => context.interactions.ClosePanel(context.argument)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The panel is unavailable in this generation.");
}
