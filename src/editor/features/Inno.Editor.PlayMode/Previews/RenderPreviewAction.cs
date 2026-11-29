using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_RENDER)]
internal sealed class RenderPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewRender>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewRender> context)
        => previews.Render(context);
}
