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
            WindowsX64BuildModule.TARGET_ID,
            [
                new BgfxShaderCompilerProfile(
                    capabilities.Create(new GraphicsApi(GraphicsApi.DIRECT3D11_ID)),
                    "windows",
                    "s_5_0",
                    "s_5_0",
                    "s_5_0"
                ),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(new GraphicsApi(GraphicsApi.DIRECT3D12_ID)),
                    "windows",
                    "s_5_0",
                    "s_5_0",
                    "s_5_0"
                ),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(new GraphicsApi(GraphicsApi.VULKAN_ID)),
                    "windows",
                    "spirv",
                    "spirv",
                    "spirv"
                ),
                new BgfxShaderCompilerProfile(capabilities.Create(new GraphicsApi(GraphicsApi.OPEN_GL_ID)), "windows", "430", "430", "430")
            ]
        );
    }

    /// <summary>
    /// Gets the immutable configuration shared by this platform's products and publication module.
    /// </summary>
    public BgfxShaderTargetProfile target { get; }
}
