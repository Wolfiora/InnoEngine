using System;
using System.IO;
using Xunit;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Integration.BrowserWasm32.Bgfx;
using Inno.Integration.MacOSArm64.Bgfx;
using Inno.Integration.WindowsX64.Bgfx;
using Inno.Rendering;

namespace Inno.Build.Products.Tests;

public sealed class PlatformBackendIntegrationTests
{
    private readonly StandardBuildDistribution.Factory m_standardBuildDistributionFactory = new();

    [Fact]
    public void IntegrationsPreserveExactShaderAndNativeTargetIdentities()
    {
        var windows = new WindowsX64BgfxIntegration();
        var mac = new MacOSArm64BgfxIntegration();
        var browser = new BrowserWasm32BgfxIntegration();
        Assert.Equal("windows-x64", windows.nativeProfile.targetID);
        Assert.Equal("macos-arm64", mac.nativeProfile.targetID);
        var context = new BuildCompositionContext(
            "explicit-sdk",
            Path.GetTempPath(),
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        StandardBuildDistribution standard = m_standardBuildDistributionFactory.Create(context);
        StandardBuildDistribution other = m_standardBuildDistributionFactory.Create(context);
        foreach ((BgfxShaderTargetProfile expected, GraphicsApi api) in new[]
        {
            (windows.shaderProfile, new GraphicsApi(GraphicsApi.DIRECT3D11_ID)),
            (mac.shaderProfile, new GraphicsApi(GraphicsApi.METAL_ID)),
            (browser.shaderProfile, new GraphicsApi(GraphicsApi.OPEN_GLES_ID))
        }) {
            var target = new BuildTargetID(expected.id);
            BgfxShaderTargetProfile actual = standard.ResolveShaderTarget(target);
            Assert.Equal(expected.id, actual.id);
            Assert.Equal(expected.Resolve(api).key, actual.Resolve(api).key);
            Assert.Same(actual, standard.ResolveShaderTarget(target));
            Assert.NotSame(actual, other.ResolveShaderTarget(target));
        }
    }
}
