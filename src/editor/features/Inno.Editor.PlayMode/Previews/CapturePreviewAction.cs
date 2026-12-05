using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_CAPTURE,
    description = "Renders the target preview at the project's Game presentation size when it is not rendered yet, waits until "
                  + "its output contains every compiled shader and texture, and writes it to a PNG file; the result "
                  + "returns path, mimeType, width and height once the file exists, or why the capture could not finish."
)]
internal sealed class CapturePreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewCapture>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewCapture> context)
        => previews.CaptureImage(context);
}
