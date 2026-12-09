namespace Inno.Rendering;

/// <summary>
/// A raster attachment in one graph capture.
/// </summary>
public sealed class RenderGraphAttachmentSnapshot
{
    internal RenderGraphAttachmentSnapshot(
        int resourceIndex,
        int slot,
        bool isDepth,
        int mipLevel,
        int arrayLayer,
        RenderLoadAction loadAction,
        RenderStoreAction storeAction
    ) {
        this.resourceIndex = resourceIndex;
        this.slot = slot;
        this.isDepth = isDepth;
        this.mipLevel = mipLevel;
        this.arrayLayer = arrayLayer;
        this.loadAction = loadAction;
        this.storeAction = storeAction;
    }

    /// <summary>
    /// The index of the texture in the capture's resource list.
    /// </summary>
    public int resourceIndex { get; }

    /// <summary>
    /// The color attachment slot, or zero for depth.
    /// </summary>
    public int slot { get; }

    /// <summary>
    /// Whether this is a depth or depth-stencil attachment.
    /// </summary>
    public bool isDepth { get; }

    /// <summary>
    /// The attached mip level.
    /// </summary>
    public int mipLevel { get; }

    /// <summary>
    /// The attached array layer.
    /// </summary>
    public int arrayLayer { get; }

    /// <summary>
    /// The attachment load action.
    /// </summary>
    public RenderLoadAction loadAction { get; }

    /// <summary>
    /// The attachment store action.
    /// </summary>
    public RenderStoreAction storeAction { get; }
}
