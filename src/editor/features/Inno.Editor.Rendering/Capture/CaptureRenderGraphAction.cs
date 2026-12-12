using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Rendering;

namespace Inno.Editor.Rendering;

[EditorAction(RenderGraphActionIDs.CAPTURE, description = "Captures the next final Editor render graph for inspection.")]
internal sealed class CaptureRenderGraphAction(EditorRenderingModule rendering) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => rendering.graphCapture is null
           ? EditorActionAvailability.Unavailable("Frame capture is unavailable.")
           : EditorActionAvailability.available;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => rendering.graphCapture is IRenderGraphCapture capture
           ? EditorActionResult.Pending(CompleteAsync(capture.CaptureGraphAsync(), context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "Frame capture is unavailable.");

    private static async Task<EditorActionResult> CompleteAsync(
        Task<RenderGraphSnapshot> capture,
        CancellationToken cancellationToken
    ) {
        RenderGraphSnapshot snapshot = await capture.WaitAsync(cancellationToken).ConfigureAwait(false);
        return EditorActionResult.SuccessWithValues(
            new Dictionary<string, string>
            {
                ["frameIndex"] = snapshot.frameIndex.ToString(CultureInfo.InvariantCulture),
                ["compiled"] = snapshot.succeeded ? "true" : "false"
            }
        );
    }
}
