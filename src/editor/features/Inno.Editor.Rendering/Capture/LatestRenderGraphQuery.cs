using Inno.Editor.Interactions;
using Inno.Rendering;

namespace Inno.Editor.Rendering;

[EditorQuery(
    RenderGraphActionIDs.LATEST_GRAPH_QUERY,
    description = "Reads the latest detached render graph capture for this Editor workspace."
)]
internal sealed class LatestRenderGraphQuery(EditorRenderingModule rendering) : EditorQuery<RenderGraphSnapshot?>
{
    /// <inheritdoc/>
    protected override RenderGraphSnapshot? Capture(EditorQueryContext context) => rendering.graphCapture?.latestGraphCapture;
}
