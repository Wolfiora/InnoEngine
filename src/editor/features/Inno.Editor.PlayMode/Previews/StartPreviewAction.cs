using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(EditorPreviewActionIDs.C_START)]
internal sealed class StartPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewStart>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewStart> context)
        => previews.Start(context);
}
