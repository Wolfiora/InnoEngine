using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_RENDER,
    description = "Renders the target isolated scene preview into its output image."
)]
internal sealed class RenderPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewRender>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewRender> context)
        => previews.Render(context);
}
