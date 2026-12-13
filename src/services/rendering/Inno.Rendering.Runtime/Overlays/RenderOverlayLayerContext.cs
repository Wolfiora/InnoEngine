using System;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Borrows the current frame graph so an overlay source can draw its own content into a transient overlay layer.
/// </summary>
/// <remarks>
/// The layer is uninitialized; the source must write it, normally by clearing it to transparent before drawing.
/// It holds straight-alpha color like a texture overlay. Every handle is valid only during the callback and the
/// graph it records. Passes must declare their real resource access. If recording throws or the graph rejects the
/// additions, only this overlay is rolled back.
/// </remarks>
public sealed class RenderOverlayLayerContext
{
    internal RenderOverlayLayerContext(
        RenderGraphBuilder graph,
        RenderTextureHandle layer,
        RenderTextureDescriptor layerDescriptor,
        RenderOverlayContext output,
        IRenderFrameUploadService uploads,
        IRenderResourceService resources
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(layerDescriptor);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentNullException.ThrowIfNull(resources);
        this.graph = graph;
        this.layer = layer;
        this.layerDescriptor = layerDescriptor;
        this.output = output;
        this.uploads = uploads;
        this.resources = resources;
    }

    /// <summary>
    /// Gets the frame graph being recorded.
    /// </summary>
    public RenderGraphBuilder graph { get; }

    /// <summary>
    /// Gets the transient layer, sized to the overlay destination, that the source must write.
    /// </summary>
    public RenderTextureHandle layer { get; }

    /// <summary>
    /// Gets the layer extent, format and usage.
    /// </summary>
    public RenderTextureDescriptor layerDescriptor { get; }

    /// <summary>
    /// Gets the output the overlay covers.
    /// </summary>
    public RenderOverlayContext output { get; }

    /// <summary>
    /// Gets the frame-scoped upload service for transient vertex, index and storage data.
    /// </summary>
    public IRenderFrameUploadService uploads { get; }

    /// <summary>
    /// Gets the persistent resource service for source-owned textures, buffers and pipelines.
    /// </summary>
    public IRenderResourceService resources { get; }
}
