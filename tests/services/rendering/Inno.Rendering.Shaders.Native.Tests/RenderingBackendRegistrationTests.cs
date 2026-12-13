using System;
using Xunit;
using Inno.Adapter.Rendering;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Integration.WindowsX64.Bgfx;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed class RenderingBackendRegistrationTests
{
    [Fact]
    public void RuntimeAndAuthoringRegistrationsAreOpenAndPairedBeforeDeviceCreation()
    {
        var id = new RenderingBackendID("tests.independent-renderer");
        var provider = new RuntimeProvider(id);
        var runtime = new RenderingBackendCatalog([provider]);
        var authoring = new RenderingAuthoringBackendCatalog(runtime, [new AuthoringProvider(id)]);
        Assert.Equal(id, Assert.Single(runtime.supportedBackends));
        Assert.Equal(id, Assert.Single(authoring.supportedBackends));
        Assert.False(provider.wasCreated);
        Assert.Throws<NotSupportedException>(
            () => runtime.CreateDevice(new RenderingBackendID(RenderingBackendID.BGFX), new RenderingBackendOptions())
        );
        Assert.False(provider.wasCreated);
    }

    [Fact]
    public void DuplicateUnassignedAndUnpairedRegistrationsFail()
    {
        var id = new RenderingBackendID("tests.renderer");
        Assert.Throws<ArgumentException>(() => new RenderingBackendCatalog([new RuntimeProvider(id), new RuntimeProvider(id)]));
        Assert.Throws<ArgumentException>(() => new RenderingBackendCatalog([new RuntimeProvider(default)]));
        var runtime = new RenderingBackendCatalog([new RuntimeProvider(id)]);
        Assert.Throws<ArgumentException>(() => new RenderingAuthoringBackendCatalog(runtime, []));
        Assert.Throws<ArgumentException>(
            () => new RenderingAuthoringBackendCatalog(runtime, [new AuthoringProvider(new RenderingBackendID(RenderingBackendID.BGFX))])
        );
        Assert.Throws<ArgumentException>(() => new RenderingBackendID("invalid id"));
        Assert.False(default(RenderingBackendID).isValid);
    }

    private sealed class RuntimeProvider(RenderingBackendID id) : RenderingBackendProvider(id)
    {
        public bool wasCreated { get; private set; }

        public override IRenderDevice CreateDevice(RenderingBackendOptions options)
        {
            wasCreated = true;
            throw new InvalidOperationException("These registration tests must not create a GPU device.");
        }

        public override IRenderLayerCompositionProgramProvider CreateCompositionProgramProvider()
            => throw new InvalidOperationException("These registration tests do not create composition programs.");
    }

    private sealed class AuthoringProvider(RenderingBackendID id) : RenderingAuthoringBackendProvider(id)
    {
        private readonly WindowsX64BgfxShaderProfiles m_profiles = new();

        public override IShaderCompilerToolchain CreateShaderCompilerToolchain()
            => new BgfxShadercToolchain(m_profiles.target);

        public override ITextureTargetCompiler CreateTextureTargetCompiler() => new BgfxTextureTargetCompiler();
    }
}
