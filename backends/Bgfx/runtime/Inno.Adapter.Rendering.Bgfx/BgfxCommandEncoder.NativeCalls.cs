using Inno.Native.Bgfx;

namespace Inno.Adapter.Rendering.Bgfx;

internal sealed unsafe partial class BgfxCommandEncoder
{
    private void EncoderBlit(
        bgfx.TextureHandle dst,
        byte dstMip,
        ushort dstX,
        ushort dstY,
        ushort dstZ,
        bgfx.TextureHandle src,
        byte srcMip,
        ushort srcX,
        ushort srcY,
        ushort srcZ,
        ushort width,
        ushort height,
        ushort depth
    ) => m_device.nativeContext.Raw.encoder_blit(
        m_encoder,
        m_viewID,
        &dst,
        dstMip,
        dstX,
        dstY,
        dstZ,
        &src,
        srcMip,
        srcX,
        srcY,
        srcZ,
        width,
        height,
        depth
    );

    private void EncoderDispatch(
        bgfx.ProgramHandle program,
        uint numX,
        uint numY,
        uint numZ,
        byte flags
    ) => m_device.nativeContext.Raw.encoder_dispatch(m_encoder, m_viewID, &program, numX, numY, numZ, flags);

    private void EncoderDispatchIndirect(
        bgfx.ProgramHandle program,
        bgfx.IndirectBufferHandle indirectHandle,
        uint start,
        uint count,
        byte flags
    ) => m_device.nativeContext.Raw.encoder_dispatch_indirect(m_encoder, m_viewID, &program, &indirectHandle, start, count, flags);

    private void EncoderSetComputeDynamicIndexBuffer(
        byte stage,
        bgfx.DynamicIndexBufferHandle handle,
        bgfx.Access access
    ) => m_device.nativeContext.Raw.encoder_set_compute_dynamic_index_buffer(m_encoder, stage, &handle, access);

    private void EncoderSetComputeDynamicVertexBuffer(
        byte stage,
        bgfx.DynamicVertexBufferHandle handle,
        bgfx.Access access
    ) => m_device.nativeContext.Raw.encoder_set_compute_dynamic_vertex_buffer(m_encoder, stage, &handle, access);

    private void EncoderSetComputeIndexBuffer(
        byte stage,
        bgfx.IndexBufferHandle handle,
        bgfx.Access access
    ) => m_device.nativeContext.Raw.encoder_set_compute_index_buffer(m_encoder, stage, &handle, access);

    private void EncoderSetComputeIndirectBuffer(
        byte stage,
        bgfx.IndirectBufferHandle handle,
        bgfx.Access access
    ) => m_device.nativeContext.Raw.encoder_set_compute_indirect_buffer(m_encoder, stage, &handle, access);

    private void EncoderSetComputeVertexBuffer(
        byte stage,
        bgfx.VertexBufferHandle handle,
        bgfx.Access access
    ) => m_device.nativeContext.Raw.encoder_set_compute_vertex_buffer(m_encoder, stage, &handle, access);

    private void EncoderSetDynamicIndexBuffer(
        bgfx.DynamicIndexBufferHandle handle,
        uint firstIndex,
        uint numIndices
    ) => m_device.nativeContext.Raw.encoder_set_dynamic_index_buffer(m_encoder, &handle, firstIndex, numIndices);

    private void EncoderSetDynamicVertexBuffer(
        byte stream,
        bgfx.DynamicVertexBufferHandle handle,
        uint startVertex,
        uint numVertices
    ) => m_device.nativeContext.Raw.encoder_set_dynamic_vertex_buffer(m_encoder, stream, &handle, startVertex, numVertices);

    private void EncoderSetDynamicVertexBufferWithLayout(
        byte stream,
        bgfx.DynamicVertexBufferHandle handle,
        uint startVertex,
        uint numVertices,
        bgfx.VertexLayoutHandle layoutHandle
    ) => m_device.nativeContext.Raw.encoder_set_dynamic_vertex_buffer_with_layout(
        m_encoder,
        stream,
        &handle,
        startVertex,
        numVertices,
        &layoutHandle
    );

    private void EncoderSetImage(
        byte stage,
        bgfx.TextureHandle handle,
        byte mip,
        bgfx.Access access,
        bgfx.TextureFormat format
    ) => m_device.nativeContext.Raw.encoder_set_image(m_encoder, stage, &handle, mip, access, format);

    private void EncoderSetIndexBuffer(
        bgfx.IndexBufferHandle handle,
        uint firstIndex,
        uint numIndices
    ) => m_device.nativeContext.Raw.encoder_set_index_buffer(m_encoder, &handle, firstIndex, numIndices);

    private void EncoderSetInstanceDataFromDynamicVertexBuffer(
        bgfx.DynamicVertexBufferHandle handle,
        uint startVertex,
        uint count
    ) => m_device.nativeContext.Raw.encoder_set_instance_data_from_dynamic_vertex_buffer(m_encoder, &handle, startVertex, count);

    private void EncoderSetInstanceDataFromVertexBuffer(
        bgfx.VertexBufferHandle handle,
        uint startVertex,
        uint count
    ) => m_device.nativeContext.Raw.encoder_set_instance_data_from_vertex_buffer(m_encoder, &handle, startVertex, count);

    private void EncoderSetTexture(
        byte stage,
        bgfx.UniformHandle sampler,
        bgfx.TextureHandle handle,
        uint flags
    ) => m_device.nativeContext.Raw.encoder_set_texture(m_encoder, stage, &sampler, &handle, flags);

    private void EncoderSetUniform(
        bgfx.UniformHandle handle,
        void* value,
        ushort count
    ) => m_device.nativeContext.Raw.encoder_set_uniform(m_encoder, &handle, value, count);

    private void EncoderSetVertexBuffer(
        byte stream,
        bgfx.VertexBufferHandle handle,
        uint startVertex,
        uint numVertices
    ) => m_device.nativeContext.Raw.encoder_set_vertex_buffer(m_encoder, stream, &handle, startVertex, numVertices);

    private void EncoderSetVertexBufferWithLayout(
        byte stream,
        bgfx.VertexBufferHandle handle,
        uint startVertex,
        uint numVertices,
        bgfx.VertexLayoutHandle layoutHandle
    ) => m_device.nativeContext.Raw.encoder_set_vertex_buffer_with_layout(
        m_encoder,
        stream,
        &handle,
        startVertex,
        numVertices,
        &layoutHandle
    );

    private void EncoderSubmit(
        bgfx.ProgramHandle program,
        uint depth,
        byte flags
    ) => m_device.nativeContext.Raw.encoder_submit(m_encoder, m_viewID, &program, depth, flags);

    private void EncoderSubmitIndirect(
        bgfx.ProgramHandle program,
        bgfx.IndirectBufferHandle indirectHandle,
        uint start,
        uint count,
        uint depth,
        byte flags
    ) => m_device.nativeContext.Raw.encoder_submit_indirect(m_encoder, m_viewID, &program, &indirectHandle, start, count, depth, flags);
}
