using System;
using System.Collections.Generic;
using Inno.Native.Bgfx;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx;

internal readonly struct BgfxCapabilityMapper
{
    /// <summary>
    /// Creates the target representation from the supplied native value.
    /// </summary>
    /// <param name="caps">
    /// The caps consumed by from native; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated graphics capabilities that represents the completed operation.
    /// </returns>
    public unsafe GraphicsCapabilities FromNative(bgfx.Caps* caps)
    {
        if (caps is null)
        {
            throw new InvalidOperationException("BGFX returned no device capability structure.");
        }

        GraphicsCapability features = GraphicsCapability.None;
        bgfx.CapsFlags supported = (bgfx.CapsFlags)caps->supported;
        if ((supported & bgfx.CapsFlags.Compute) != 0)
        {
            features |= GraphicsCapability.Compute;
        }

        if ((supported & bgfx.CapsFlags.ImageRw) != 0)
        {
            features |= GraphicsCapability.StorageBuffer | GraphicsCapability.StorageTexture;
        }

        if ((supported & bgfx.CapsFlags.DrawIndirect) != 0)
        {
            features |= GraphicsCapability.Indirect;
        }

        if ((supported & bgfx.CapsFlags.BlendIndependent) != 0)
        {
            features |= GraphicsCapability.IndependentBlend;
        }

        if ((supported & bgfx.CapsFlags.RendererMultithreaded) != 0)
        {
            features |= GraphicsCapability.ConcurrentEncoders;
        }

        if ((supported & bgfx.CapsFlags.TextureBlit) != 0)
        {
            features |= GraphicsCapability.TextureBlit;
        }

        if ((supported & bgfx.CapsFlags.AlphaToCoverage) != 0)
        {
            features |= GraphicsCapability.AlphaToCoverage;
        }

        if ((supported & bgfx.CapsFlags.Index32) != 0)
        {
            features |= GraphicsCapability.Index32;
        }

        if ((supported & bgfx.CapsFlags.Instancing) != 0)
        {
            features |= GraphicsCapability.Instancing;
        }

        if ((supported & bgfx.CapsFlags.SwapChain) != 0)
        {
            features |= GraphicsCapability.SwapChain;
        }

        if ((supported & bgfx.CapsFlags.Texture2dArray) != 0)
        {
            features |= GraphicsCapability.Texture2DArray;
        }

        if ((supported & bgfx.CapsFlags.Texture3d) != 0)
        {
            features |= GraphicsCapability.Texture3D;
        }

        if ((supported & bgfx.CapsFlags.TextureCubeArray) != 0)
        {
            features |= GraphicsCapability.TextureCubeArray;
        }

        if ((supported & bgfx.CapsFlags.VertexAttribHalf) != 0)
        {
            features |= GraphicsCapability.VertexAttributeHalf;
        }

        if ((supported & bgfx.CapsFlags.VertexAttribUint10) != 0)
        {
            features |= GraphicsCapability.VertexAttributeUInt10;
        }

        if ((supported & bgfx.CapsFlags.VertexId) != 0)
        {
            features |= GraphicsCapability.ProceduralDraw;
        }

        if ((supported & bgfx.CapsFlags.FragmentDepth) != 0)
        {
            features |= GraphicsCapability.FragmentDepth;
        }

        if ((supported & bgfx.CapsFlags.TextureReadBack) != 0)
        {
            features |= GraphicsCapability.TextureReadback;
        }

        List<RenderTextureFormat> sampled = [];
        List<RenderTextureFormat> sampled3D = [];
        List<RenderTextureFormat> sampledCube = [];
        List<RenderTextureFormat> renderTargets = [];
        List<RenderTextureFormat> multisampleRenderTargets = [];
        List<RenderTextureFormat> storageRead = [];
        List<RenderTextureFormat> storageWrite = [];
        foreach (RenderTextureFormat format in Enum.GetValues<RenderTextureFormat>())
        {
            bgfx.TextureFormat nativeFormat = ToNativeFormat(format);
            bgfx.CapsFormatFlags formatCaps = (bgfx.CapsFormatFlags)caps->formats[(int)nativeFormat];
            bgfx.CapsFormatFlags sampledFlag = format == RenderTextureFormat.RGBA8Srgb
                                               ? bgfx.CapsFormatFlags.Texture2dSrgb
                                               : bgfx.CapsFormatFlags.Texture2d;
            if ((formatCaps & sampledFlag) != 0)
            {
                sampled.Add(format);
            }

            bgfx.CapsFormatFlags sampled3DFlag = format == RenderTextureFormat.RGBA8Srgb
                                                 ? bgfx.CapsFormatFlags.Texture3dSrgb
                                                 : bgfx.CapsFormatFlags.Texture3d;
            if ((formatCaps & sampled3DFlag) != 0)
            {
                sampled3D.Add(format);
            }

            bgfx.CapsFormatFlags sampledCubeFlag = format == RenderTextureFormat.RGBA8Srgb
                                                   ? bgfx.CapsFormatFlags.TextureCubeSrgb
                                                   : bgfx.CapsFormatFlags.TextureCube;
            if ((formatCaps & sampledCubeFlag) != 0)
            {
                sampledCube.Add(format);
            }

            if ((formatCaps & bgfx.CapsFormatFlags.TextureFramebuffer) != 0)
            {
                renderTargets.Add(format);
            }

            if ((formatCaps & bgfx.CapsFormatFlags.TextureFramebufferMsaa) != 0)
            {
                multisampleRenderTargets.Add(format);
            }

            if ((formatCaps & bgfx.CapsFormatFlags.TextureImageRead) != 0)
            {
                storageRead.Add(format);
            }

            if ((formatCaps & bgfx.CapsFormatFlags.TextureImageWrite) != 0)
            {
                storageWrite.Add(format);
            }
        }

        return new GraphicsCapabilities(
            ToGraphicsApi(caps->rendererType),
            features,
            new GraphicsLimits(
                checked((int)caps->limits.maxViews),
                checked((int)caps->limits.maxFBAttachments),
                checked((int)caps->limits.maxTextureSize),
                checked((int)caps->limits.maxComputeBindings)
            ),
            sampled,
            renderTargets,
            storageRead,
            storageWrite,
            caps->originBottomLeft != 0,
            caps->homogeneousDepth != 0,
            sampled3D,
            sampledCube,
            multisampleRenderTargets
        );
    }

    /// <summary>
    /// Converts this value to its native renderer representation.
    /// </summary>
    /// <param name="backend">
    /// The backend consumed by to native renderer; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated bgfx.renderer type that represents the completed operation.
    /// </returns>
    public bgfx.RendererType ToNativeRenderer(GraphicsApi backend)
    {
        if (backend == new GraphicsApi(GraphicsApi.NOOP_ID))
        {
            return bgfx.RendererType.Noop;
        }
        if (backend == new GraphicsApi(GraphicsApi.DIRECT3D11_ID))
        {
            return bgfx.RendererType.Direct3d11;
        }
        if (backend == new GraphicsApi(GraphicsApi.DIRECT3D12_ID))
        {
            return bgfx.RendererType.Direct3d12;
        }
        if (backend == new GraphicsApi(GraphicsApi.METAL_ID))
        {
            return bgfx.RendererType.Metal;
        }
        if (backend == new GraphicsApi(GraphicsApi.VULKAN_ID))
        {
            return bgfx.RendererType.Vulkan;
        }
        if (backend == new GraphicsApi(GraphicsApi.OPEN_GL_ID))
        {
            return bgfx.RendererType.OpenGL;
        }
        if (backend == new GraphicsApi(GraphicsApi.OPEN_GLES_ID))
        {
            return bgfx.RendererType.OpenGLES;
        }
        if (backend == new GraphicsApi(GraphicsApi.WEB_GPU_ID))
        {
            return bgfx.RendererType.WebGPU;
        }
        throw new NotSupportedException($"BGFX does not support graphics backend '{backend}'.");
    }

    /// <summary>
    /// Converts this value to its graphics backend representation.
    /// </summary>
    /// <param name="backend">
    /// The backend consumed by to graphics backend; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated graphics backend that represents the completed operation.
    /// </returns>
    public GraphicsApi ToGraphicsApi(bgfx.RendererType backend)
        => backend switch
    {
        bgfx.RendererType.Noop => new GraphicsApi(GraphicsApi.NOOP_ID),
        bgfx.RendererType.Direct3d11 => new GraphicsApi(GraphicsApi.DIRECT3D11_ID),
        bgfx.RendererType.Direct3d12 => new GraphicsApi(GraphicsApi.DIRECT3D12_ID),
        bgfx.RendererType.Metal => new GraphicsApi(GraphicsApi.METAL_ID),
        bgfx.RendererType.Vulkan => new GraphicsApi(GraphicsApi.VULKAN_ID),
        bgfx.RendererType.OpenGL => new GraphicsApi(GraphicsApi.OPEN_GL_ID),
        bgfx.RendererType.OpenGLES => new GraphicsApi(GraphicsApi.OPEN_GLES_ID),
        bgfx.RendererType.WebGPU => new GraphicsApi(GraphicsApi.WEB_GPU_ID),
        _ => throw new NotSupportedException($"BGFX renderer '{backend}' has no public Rendering.Core mapping.")
    };

    /// <summary>
    /// Converts this value to its native format representation.
    /// </summary>
    /// <param name="format">
    /// The format consumed by to native format; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated bgfx.texture format that represents the completed operation.
    /// </returns>
    public bgfx.TextureFormat ToNativeFormat(RenderTextureFormat format)
        => format switch
    {
        RenderTextureFormat.R8 => bgfx.TextureFormat.R8,
        RenderTextureFormat.RG8 => bgfx.TextureFormat.RG8,
        RenderTextureFormat.RGBA8 => bgfx.TextureFormat.RGBA8,
        RenderTextureFormat.RGBA8Srgb => bgfx.TextureFormat.RGBA8,
        RenderTextureFormat.RGB10A2 => bgfx.TextureFormat.RGB10A2,
        RenderTextureFormat.RG11B10Float => bgfx.TextureFormat.RG11B10F,
        RenderTextureFormat.RGBA16Float => bgfx.TextureFormat.RGBA16F,
        RenderTextureFormat.R32Float => bgfx.TextureFormat.R32f,
        RenderTextureFormat.Depth24Stencil8 => bgfx.TextureFormat.D24s8,
        RenderTextureFormat.Depth32Float => bgfx.TextureFormat.D32f,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
