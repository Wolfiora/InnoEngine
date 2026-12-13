using System;
using Xunit;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Rendering;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;
using Inno.Testing.Bgfx;

namespace Inno.Build.Toolchains.Bgfx.Tests;

public sealed class BgfxShaderTargetTests
{
    private readonly ShaderProfileFixture m_profiles = new();

    [Fact]
    public void MetalProfileIsOwnedByMacBgfxToolchain()
    {
        GraphicsCapabilities capabilities = ShaderProfileFixture.CreateCapabilities(
            GraphicsApi.metal,
            GraphicsCapability.Compute
        );
        var toolchain = new BgfxShadercToolchain(m_profiles.mac);

        ShaderCompileTarget target = toolchain.CreateTarget(capabilities);

        Assert.Contains("bgfx-shaderc:fixture-mac:", target.profileKey, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() =>
            new BgfxShadercToolchain(m_profiles.windows).CreateTarget(capabilities));
    }

    [Fact]
    public void Direct3DAndMetalTargetsSelectProfilesWithoutForkingShaderSource()
    {
        ShaderCompileTarget metal = new BgfxShadercToolchain(m_profiles.mac)
            .CreateTarget(ShaderProfileFixture.CreateCapabilities(GraphicsApi.metal, GraphicsCapability.Compute));
        ShaderCompileTarget direct3D = new BgfxShadercToolchain(m_profiles.windows)
            .CreateTarget(ShaderProfileFixture.CreateCapabilities(GraphicsApi.direct3D11, GraphicsCapability.Compute));

        Assert.Equal(GraphicsApi.metal, metal.capabilities.backend);
        Assert.Equal(GraphicsApi.direct3D11, direct3D.capabilities.backend);
        Assert.NotEqual(metal.profileKey, direct3D.profileKey);
    }

    [Fact]
    public void BrowserProfileRequiresWebGlWithoutCompute()
    {
        var toolchain = new BgfxShadercToolchain(ShaderProfileFixture.browser);

        ShaderCompileTarget target = toolchain.CreateTarget(
            ShaderProfileFixture.CreateCapabilities(GraphicsApi.openGLES, GraphicsCapability.None)
        );

        Assert.Contains("bgfx-shaderc:fixture-browser:", target.profileKey, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => toolchain.CreateTarget(
            ShaderProfileFixture.CreateCapabilities(GraphicsApi.openGLES, GraphicsCapability.Compute)
        ));
        Assert.Throws<NotSupportedException>(() => toolchain.CreateTarget(
            ShaderProfileFixture.CreateCapabilities(GraphicsApi.openGL, GraphicsCapability.None)
        ));
    }
}
