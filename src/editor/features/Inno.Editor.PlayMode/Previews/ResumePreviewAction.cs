using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_RESUME)]
internal sealed class ResumePreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, EditorPreviewActionIDs.C_RESUME);
}
