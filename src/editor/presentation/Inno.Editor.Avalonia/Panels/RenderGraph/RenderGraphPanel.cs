using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(RenderGraphPanel.ID, "Render Graph Viewer", order: 510, defaultOpen: false, menuPath: "Diagnostics")]
[Icon(IconIDs.STATISTICS)]
internal sealed class RenderGraphPanel : AvaloniaViewPanel<AvaloniaRenderGraphViewer>
{
    internal const string ID = "diagnostics.render-graph";

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Bottom;

    /// <inheritdoc/>
    protected override AvaloniaRenderGraphViewer CreateView(EditorContext context) => new(context.modules);
}
