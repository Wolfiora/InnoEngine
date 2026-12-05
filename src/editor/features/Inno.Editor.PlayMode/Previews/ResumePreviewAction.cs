using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_RESUME, description = "Resumes the target paused isolated scene preview.")]
internal sealed class ResumePreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, context.target, EditorPreviewActionIDs.C_RESUME);
}
