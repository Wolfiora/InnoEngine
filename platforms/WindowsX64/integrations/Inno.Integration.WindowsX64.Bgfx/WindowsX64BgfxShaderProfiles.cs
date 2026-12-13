using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Build.WindowsX64;
using Inno.Rendering;

namespace Inno.Integration.WindowsX64.Bgfx;

/// <summary>
/// Owns explicit Windows shader dialects and offline product capabilities.
/// </summary>
public sealed class WindowsX64BgfxShaderProfiles
{
    /// <summary>
    /// Creates the shader target and its compiler profiles for one product composition.
    /// </summary>
    public WindowsX64BgfxShaderProfiles()
    {
        var capabilities = new BgfxTargetCapabilities();
        this.target = new BgfxShaderTargetProfile(
            WindowsX64BuildModule.target.id.value,
            [
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.direct3D11),
                    "windows",
                    "s_5_0",
                    "s_5_0",
                    "s_5_0"
                ),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.direct3D12),
                    "windows",
                    "s_5_0",
                    "s_5_0",
                    "s_5_0"
                ),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.vulkan),
                    "windows",
                    "spirv",
                    "spirv",
                    "spirv"
                ),
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.openGL), "windows", "430", "430", "430")
            ]
        );
    }

    /// <summary>
    /// Gets the immutable configuration shared by this platform's products and publication module.
    /// </summary>
    public BgfxShaderTargetProfile target { get; }
}
