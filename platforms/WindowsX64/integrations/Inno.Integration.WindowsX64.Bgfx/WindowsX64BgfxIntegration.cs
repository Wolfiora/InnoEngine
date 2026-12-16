using System;
using Inno.Build.Composition;
using Inno.Build.Toolchains.Bgfx;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Rendering;

namespace Inno.Integration.WindowsX64.Bgfx;

/// <summary>
/// Connects platform publication facts to BGFX compilation without owning a product component list.
/// </summary>
public sealed class WindowsX64BgfxIntegration
{
    private readonly WindowsX64BgfxShaderProfiles m_shaders = new();

    /// <summary>
    /// Gets the immutable SDK invocation for this platform and backend pairing.
    /// </summary>
    public static BgfxNativeBuildProfile nativeProfile { get; } = new WindowsX64BgfxBuildProfile();

    /// <summary>
    /// Gets the explicit shader configuration used by this integration.
    /// </summary>
    public BgfxShaderTargetProfile shaderProfile => m_shaders.target;

    /// <summary>
    /// Creates the scoped content factory using the caller's protected offline tool deployment.
    /// </summary>
    /// <param name="tools">
    /// The borrowed executables and shader includes, retained through every compiler created by this factory.
    /// </param>
    /// <param name="selectedBackend">
    /// One explicitly selected API, or null for the publication API set.
    /// </param>
    /// <returns>
    /// A factory borrowing current authoring services without owning them or the selected tools.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The selected tools are null.
    /// </exception>
    public GameContentCompilerFactory CreateContentCompilerFactory(
        ToolRunner tools,
        GraphicsApi? selectedBackend = null
    ) {
        ArgumentNullException.ThrowIfNull(tools);
        GraphicsApi[] backends = selectedBackend is { } backend
                                 ? [backend]
                                 : [GraphicsApi.direct3D11, GraphicsApi.direct3D12, GraphicsApi.vulkan, GraphicsApi.openGL];
        return (
            assets,
            serialization,
            types
        ) => new BgfxGameContentCompiler(assets, serialization, types, shaderProfile, backends, tools);
    }
}
