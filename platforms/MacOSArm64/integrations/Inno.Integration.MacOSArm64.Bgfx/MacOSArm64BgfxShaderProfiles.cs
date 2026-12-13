using Inno.Build.MacOSArm64;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Rendering;

namespace Inno.Integration.MacOSArm64.Bgfx;

/// <summary>
/// Owns explicit MacOS shader dialects and offline product capabilities.
/// </summary>
public sealed class MacOSArm64BgfxShaderProfiles
{
    /// <summary>
    /// Creates the shader target and its compiler profiles for one product composition.
    /// </summary>
    public MacOSArm64BgfxShaderProfiles()
    {
        var capabilities = new BgfxTargetCapabilities();
        this.target = new BgfxShaderTargetProfile(
            MacOSArm64BuildModule.target.id.value,
            [
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.metal), "osx", "metal", "metal", "metal"),
                new BgfxShaderCompilerProfile(
                    capabilities.Create(GraphicsApi.vulkan),
                    "osx",
                    "spirv",
                    "spirv",
                    "spirv",
                    ["BGFX_SHADER_LANGUAGE_SPIRV=1"]
                ),
                new BgfxShaderCompilerProfile(capabilities.Create(GraphicsApi.openGL), "osx", "430", "430", "430")
            ]
        );
    }

    /// <summary>
    /// Gets the immutable configuration shared by this platform's products and publication module.
    /// </summary>
    public BgfxShaderTargetProfile target { get; }
}
