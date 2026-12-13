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
        GraphicsCapabilities capabilities = m_profiles.CreateCapabilities(
            new GraphicsApi(GraphicsApi.METAL_ID),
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
            .CreateTarget(m_profiles.CreateCapabilities(new GraphicsApi(GraphicsApi.METAL_ID), GraphicsCapability.Compute));
        ShaderCompileTarget direct3D = new BgfxShadercToolchain(m_profiles.windows)
            .CreateTarget(m_profiles.CreateCapabilities(new GraphicsApi(GraphicsApi.DIRECT3D11_ID), GraphicsCapability.Compute));

        Assert.Equal(new GraphicsApi(GraphicsApi.METAL_ID), metal.capabilities.backend);
        Assert.Equal(new GraphicsApi(GraphicsApi.DIRECT3D11_ID), direct3D.capabilities.backend);
        Assert.NotEqual(metal.profileKey, direct3D.profileKey);
    }

    [Fact]
    public void BrowserProfileRequiresWebGlWithoutCompute()
    {
        var toolchain = new BgfxShadercToolchain(m_profiles.browser);

        ShaderCompileTarget target = toolchain.CreateTarget(
            m_profiles.CreateCapabilities(new GraphicsApi(GraphicsApi.OPEN_GLES_ID), GraphicsCapability.None)
        );

        Assert.Contains("bgfx-shaderc:fixture-browser:", target.profileKey, StringComparison.Ordinal);
        Assert.Throws<NotSupportedException>(() => toolchain.CreateTarget(
            m_profiles.CreateCapabilities(new GraphicsApi(GraphicsApi.OPEN_GLES_ID), GraphicsCapability.Compute)
        ));
        Assert.Throws<NotSupportedException>(() => toolchain.CreateTarget(
            m_profiles.CreateCapabilities(new GraphicsApi(GraphicsApi.OPEN_GL_ID), GraphicsCapability.None)
        ));
    }
}
