using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_START,
    description = "Starts an isolated scene preview session for the target scene or prefab asset."
)]
internal sealed class StartPreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewStart>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewStart> context)
        => previews.Start(context);
}
