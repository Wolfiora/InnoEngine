using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_STOP,
    description = "Stops the target isolated scene preview and releases its session."
)]
internal sealed class StopPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, context.target, EditorPreviewActionIDs.C_STOP);
}
