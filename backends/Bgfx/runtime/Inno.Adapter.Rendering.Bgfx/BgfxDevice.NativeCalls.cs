using Inno.Native.Bgfx;

namespace Inno.Adapter.Rendering.Bgfx;

public sealed unsafe partial class BgfxDevice
{
    private void AttachmentInit(
        bgfx.Attachment* attachment,
        bgfx.TextureHandle handle,
        bgfx.Access access,
        ushort layer,
        ushort numLayers,
        ushort mip,
        byte resolve
    ) => nativeContext.Raw.attachment_init(attachment, &handle, access, layer, numLayers, mip, resolve);

    private bgfx.DynamicVertexBufferHandle CreateDynamicVertexBuffer(
        uint count,
        bgfx.VertexLayout* layout,
        ushort flags
    ) {
        bgfx.DynamicVertexBufferHandle result = default;
        nativeContext.Raw.create_dynamic_vertex_buffer(count, layout, flags, &result);
        return result;
    }

    private bgfx.FrameBufferHandle CreateFrameBufferFromAttachment(
        byte count,
        bgfx.Attachment* attachment,
        byte destroyTexture
    ) {
        bgfx.FrameBufferHandle result = default;
        nativeContext.Raw.create_frame_buffer_from_attachment(count, attachment, destroyTexture, &result);
        return result;
    }

    private bgfx.FrameBufferHandle CreateFrameBufferFromNwh(
        void* nwh,
        ushort width,
        ushort height,
        bgfx.TextureFormat format,
        bgfx.TextureFormat depthFormat
    ) {
        bgfx.FrameBufferHandle result = default;
        nativeContext.Raw.create_frame_buffer_from_nwh(nwh, width, height, format, depthFormat, &result);
        return result;
    }

    private bgfx.IndexBufferHandle CreateIndexBuffer(
        bgfx.Memory* memory,
        ushort flags
    ) {
        bgfx.IndexBufferHandle result = default;
        nativeContext.Raw.create_index_buffer(memory, flags, &result);
        return result;
    }

    private bgfx.ShaderHandle CreateShaderHandle(bgfx.Memory* memory)
    {
        bgfx.ShaderHandle result = default;
        nativeContext.Raw.create_shader(memory, &result);
        return result;
    }

    private bgfx.TextureHandle CreateTextureHandle(
        bgfx.Memory* memory,
        ulong flags,
        byte skip,
        bgfx.TextureInfo* info
    ) {
        bgfx.TextureHandle result = default;
        nativeContext.Raw.create_texture(memory, flags, skip, info, &result);
        return result;
    }

    private bgfx.TextureHandle CreateTexture2d(
        ushort width,
        ushort height,
        byte hasMips,
        ushort numLayers,
        bgfx.TextureFormat format,
        ulong flags,
        bgfx.Memory* memory,
        ulong external
    ) {
        bgfx.TextureHandle result = default;
        nativeContext.Raw.create_texture_2d(width, height, hasMips, numLayers, format, flags, memory, external, &result);
        return result;
    }

    private bgfx.TextureHandle CreateTexture3d(
        ushort width,
        ushort height,
        ushort depth,
        byte hasMips,
        bgfx.TextureFormat format,
        ulong flags,
        bgfx.Memory* memory,
        ulong external
    ) {
        bgfx.TextureHandle result = default;
        nativeContext.Raw.create_texture_3d(width, height, depth, hasMips, format, flags, memory, external, &result);
        return result;
    }

    private bgfx.TextureHandle CreateTextureCube(
        ushort size,
        byte hasMips,
        ushort numLayers,
        bgfx.TextureFormat format,
        ulong flags,
        bgfx.Memory* memory,
        ulong external
    ) {
        bgfx.TextureHandle result = default;
        nativeContext.Raw.create_texture_cube(size, hasMips, numLayers, format, flags, memory, external, &result);
        return result;
    }

    private bgfx.VertexBufferHandle CreateVertexBuffer(
        bgfx.Memory* memory,
        bgfx.VertexLayout* layout,
        ushort flags
    ) {
        bgfx.VertexBufferHandle result = default;
        nativeContext.Raw.create_vertex_buffer(memory, layout, flags, &result);
        return result;
    }

    private bgfx.VertexLayoutHandle CreateVertexLayout(bgfx.VertexLayout* layout)
    {
        bgfx.VertexLayoutHandle result = default;
        nativeContext.Raw.create_vertex_layout(layout, &result);
        return result;
    }

    private ushort GetShaderUniforms(
        bgfx.ShaderHandle handle,
        bgfx.UniformHandle* uniforms,
        ushort max
    ) => nativeContext.Raw.get_shader_uniforms(&handle, uniforms, max);

    private void GetUniformInfo(
        bgfx.UniformHandle handle,
        bgfx.UniformInfo* info
    ) => nativeContext.Raw.get_uniform_info(&handle, info);

    private uint ReadTexture(
        bgfx.TextureHandle handle,
        void* data,
        byte mip
    ) => nativeContext.Raw.read_texture(&handle, data, mip);

    private void SetIndexBufferName(
        bgfx.IndexBufferHandle handle,
        sbyte* name,
        int len
    ) => nativeContext.Raw.set_index_buffer_name(&handle, name, len);

    private void SetShaderName(
        bgfx.ShaderHandle handle,
        sbyte* name,
        int len
    ) => nativeContext.Raw.set_shader_name(&handle, name, len);

    private void SetTextureName(
        bgfx.TextureHandle handle,
        sbyte* name,
        int len
    ) => nativeContext.Raw.set_texture_name(&handle, name, len);

    private void SetVertexBufferName(
        bgfx.VertexBufferHandle handle,
        sbyte* name,
        int len
    ) => nativeContext.Raw.set_vertex_buffer_name(&handle, name, len);

    private void UpdateDynamicIndexBuffer(
        bgfx.DynamicIndexBufferHandle handle,
        uint startIndex,
        bgfx.Memory* memory
    ) => nativeContext.Raw.update_dynamic_index_buffer(&handle, startIndex, memory);

    private void UpdateDynamicVertexBuffer(
        bgfx.DynamicVertexBufferHandle handle,
        uint startVertex,
        bgfx.Memory* memory
    ) => nativeContext.Raw.update_dynamic_vertex_buffer(&handle, startVertex, memory);

    private void UpdateTexture2d(
        bgfx.TextureHandle handle,
        ushort layer,
        byte mip,
        ushort x,
        ushort y,
        ushort width,
        ushort height,
        bgfx.Memory* memory,
        ushort pitch
    ) => nativeContext.Raw.update_texture_2d(&handle, layer, mip, x, y, width, height, memory, pitch);

    private void UpdateTexture3d(
        bgfx.TextureHandle handle,
        byte mip,
        ushort x,
        ushort y,
        ushort z,
        ushort width,
        ushort height,
        ushort depth,
        bgfx.Memory* memory
    ) => nativeContext.Raw.update_texture_3d(&handle, mip, x, y, z, width, height, depth, memory);

    private void UpdateTextureCube(
        bgfx.TextureHandle handle,
        ushort layer,
        byte side,
        byte mip,
        ushort x,
        ushort y,
        ushort width,
        ushort height,
        bgfx.Memory* memory,
        ushort pitch
    ) => nativeContext.Raw.update_texture_cube(&handle, layer, side, mip, x, y, width, height, memory, pitch);
}
