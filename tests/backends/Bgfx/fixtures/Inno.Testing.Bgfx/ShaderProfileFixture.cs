using System;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Rendering;

namespace Inno.Testing.Bgfx;

/// <summary>
/// Defines explicit shader target fixtures shared by metadata and real compiler tests.
/// </summary>
public sealed class ShaderProfileFixture
{
    /// <summary>
    /// Creates independent desktop target profiles for one test.
    /// </summary>
    public ShaderProfileFixture()
    {
        var capabilities = new BgfxTargetCapabilities();
        this.windows = new BgfxShaderTargetProfile(
            "fixture-windows",
            [
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.direct3D11),
                    "windows",
                    "s_5_0",
                    "s_5_0",
                    "s_5_0"
                ),
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.openGL), "windows", "430", "430", "430"),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.vulkan),
                    "windows",
                    "spirv",
                    "spirv",
                    "spirv"
                )
            ]
        );
        this.mac = new BgfxShaderTargetProfile(
            "fixture-mac",
            [
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.metal), "osx", "metal", "metal", "metal"),
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.openGL), "osx", "430", "430", "430"),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.vulkan),
                    "osx",
                    "spirv",
                    "spirv",
                    "spirv",
                    ["BGFX_SHADER_LANGUAGE_SPIRV=1"]
                )
            ]
        );
    }

    /// <summary>
    /// Gets the explicit windows shader profile used by the tests.
    /// </summary>
    public BgfxShaderTargetProfile windows { get; }

    /// <summary>
    /// Gets the explicit mac shader profile used by the tests.
    /// </summary>
    public BgfxShaderTargetProfile mac { get; }

    /// <summary>
    /// Gets the explicit browser shader profile used by the tests.
    /// </summary>
    public static BgfxShaderTargetProfile browser { get; } = new(
        "fixture-browser",
        [new BgfxShaderCompilerProfile(
            new GraphicsCapabilities(
                GraphicsApi.openGLES,
                GraphicsCapability.None,
                new GraphicsLimits(256, 4, 2048, 0),
                [RenderTextureFormat.RGBA8],
                [RenderTextureFormat.RGBA8],
                [],
                [],
                true,
                true
            ),
            "asm.js",
            "300_es",
            "300_es",
            string.Empty
        )]
    );

    /// <summary>
    /// Creates the declared rendering capabilities without loading a native runtime.
    /// </summary>
    /// <param name="backend">
    /// The explicit graphics API.
    /// </param>
    /// <param name="features">
    /// The capabilities required by the test.
    /// </param>
    /// <returns>
    /// The immutable capability description.
    /// </returns>
    public static GraphicsCapabilities CreateCapabilities(
        GraphicsApi backend,
        GraphicsCapability features
    ) => new(
        backend,
        features,
        new GraphicsLimits(256, 8, 8192, 16),
        Enum.GetValues<RenderTextureFormat>(),
        Enum.GetValues<RenderTextureFormat>(),
        Enum.GetValues<RenderTextureFormat>(),
        Enum.GetValues<RenderTextureFormat>(),
        originBottomLeft: false,
        homogeneousDepth: false
    );
}
