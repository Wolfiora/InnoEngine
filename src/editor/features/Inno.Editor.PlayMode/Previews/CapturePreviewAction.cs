using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_CAPTURE,
    description = "Reads the target preview's latest rendered output back from the GPU and writes it to a PNG file; poll play/previews for completion."
)]
internal sealed class CapturePreviewAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorPreviewCapture>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorPreviewCapture> context)
        => previews.CaptureImage(context);
}
