using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_STEP)]
internal sealed class StepPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
        => previews.Control(context, EditorPreviewActionIDs.C_STEP);
}
