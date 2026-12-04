using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_STEP,
    description = "Advances the target paused isolated scene preview by one frame."
)]
internal sealed class StepPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, context.target, EditorPreviewActionIDs.C_STEP);
}
