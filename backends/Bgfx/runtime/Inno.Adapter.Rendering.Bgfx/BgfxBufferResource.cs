using Inno.Native.Bgfx;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx;

internal sealed class BgfxBufferResource
{
    internal BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        bgfx.IndirectBufferHandle handle
    ) : this(descriptor, null, RenderIndexFormat.UInt32, BgfxBufferKind.Indirect, handle.idx) {}

    internal BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        RenderVertexLayout? layout,
        bgfx.VertexBufferHandle handle
    ) : this(descriptor, layout, RenderIndexFormat.UInt32, BgfxBufferKind.Vertex, handle.idx) {}

    internal BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        RenderIndexFormat format,
        bgfx.IndexBufferHandle handle
    ) : this(descriptor, null, format, BgfxBufferKind.Index, handle.idx) {}

    internal BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        RenderVertexLayout? layout,
        bgfx.DynamicVertexBufferHandle handle
    ) : this(descriptor, layout, RenderIndexFormat.UInt32, BgfxBufferKind.DynamicVertex, handle.idx) {}

    internal BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        RenderIndexFormat format,
        bgfx.DynamicIndexBufferHandle handle
    ) : this(descriptor, null, format, BgfxBufferKind.DynamicIndex, handle.idx) {}

    private BgfxBufferResource(
        RenderBufferDescriptor descriptor,
        RenderVertexLayout? vertexLayout,
        RenderIndexFormat indexFormat,
        BgfxBufferKind kind,
        ushort nativeIndex
    ) {
        this.descriptor = descriptor;
        this.vertexLayout = vertexLayout;
        this.indexFormat = indexFormat;
        this.kind = kind;
        this.nativeIndex = nativeIndex;
    }

    /// <summary>
    /// Gets the backend-neutral descriptor used to validate and recreate this resource.
    /// </summary>
    public RenderBufferDescriptor descriptor { get; }

    /// <summary>
    /// Gets the optional vertex layout required by this resource or pipeline.
    /// </summary>
    public RenderVertexLayout? vertexLayout { get; }

    /// <summary>
    /// Gets the element width used by this index buffer.
    /// </summary>
    public RenderIndexFormat indexFormat { get; }

    /// <summary>
    /// Gets the operation kind that determines how this value is interpreted.
    /// </summary>
    public BgfxBufferKind kind { get; }

    /// <summary>
    /// Gets the BGFX dynamic-buffer index used by deferred destruction.
    /// </summary>
    public ushort nativeIndex { get; }
}
