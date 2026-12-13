using Inno.Build.BrowserWasm32;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Rendering;

namespace Inno.Integration.BrowserWasm32.Bgfx;

/// <summary>
/// Owns explicit Browser shader dialects and offline product capabilities.
/// </summary>
public sealed class BrowserWasm32BgfxShaderProfiles
{
    /// <summary>
    /// Creates the shader target and its compiler profiles for one product composition.
    /// </summary>
    public BrowserWasm32BgfxShaderProfiles()
    {
        this.target = new BgfxShaderTargetProfile(
            BrowserWasm32BuildModule.TARGET_ID,
            [
                new BgfxShaderCompilerProfile(CreateCapabilities(), "asm.js", "300_es", "300_es", string.Empty)
            ]
        );
    }

    /// <summary>
    /// Gets the immutable configuration shared by this platform's products and publication module.
    /// </summary>
    public BgfxShaderTargetProfile target { get; }

    private GraphicsCapabilities CreateCapabilities()
    {
        RenderTextureFormat[] color =
        [
            RenderTextureFormat.R8,
            RenderTextureFormat.RG8,
            RenderTextureFormat.RGBA8,
            RenderTextureFormat.RGBA8Srgb,
            RenderTextureFormat.RGB10A2
        ];
        RenderTextureFormat[] sampled = [.. color, RenderTextureFormat.Depth24Stencil8];
        return new(
            new GraphicsApi(GraphicsApi.OPEN_GLES_ID),
            GraphicsCapability.Index32 | GraphicsCapability.Instancing
            | GraphicsCapability.Texture2DArray | GraphicsCapability.Texture3D | GraphicsCapability.FragmentDepth,
            new GraphicsLimits(256, 4, 2048, 0),
            sampled,
            sampled,
            [],
            [],
            true,
            true,
            color,
            color,
            sampled
        );
    }
}
