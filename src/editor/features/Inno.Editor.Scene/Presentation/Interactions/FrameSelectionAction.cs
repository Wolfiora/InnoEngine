using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("scene/frame-selection", description = "Frames the current selection in the specified scene viewport.")]
internal sealed class FrameSelectionAction(SceneQueries queries) : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => queries.GetViewport(context.argument).FrameSelection()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "This mode cannot frame the selection.");
}
