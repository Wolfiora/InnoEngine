using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_PAUSE, description = "Pauses the target isolated scene preview.")]
internal sealed class PausePreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, context.target, EditorPreviewActionIDs.C_PAUSE);
}
