using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Testing.Runtime;

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed class ShaderSourceFrontendRegistryTests
{
    [Fact]
    public void SharedRegistryDiscoversIndependentLanguagesAndRetiresItsProviders()
    {
        _ = new BgfxShaderSourceFrontend();
        using var fixture = new Fixture();
        using (var registry = new ShaderSourceFrontendRegistry(fixture.types))
        {
            Assert.Contains("inno.shader-language.bgfx-sc", registry.languageIDs);
            Assert.Contains("tests.registry.language", registry.languageIDs);
            var request = new ShaderSourceRequest(new ShaderSourceFile("value.ishadersource", "source"), "Value", new NoIncludes());
            Assert.True(registry.Analyze("tests.registry.language", request).succeeded);
            fixture.modules.Rebuild();
            Assert.True(registry.Analyze("tests.registry.language", request).succeeded);
            Assert.True(fixture.registry.created > 1);
            Assert.Equal(fixture.registry.created - 1, fixture.registry.disposed);
        }
        Assert.Equal(fixture.registry.created, fixture.registry.disposed);
    }

    [Fact]
    public void DuplicateCandidateReleasesNewProvidersAndKeepsPreviousSnapshotUsable()
    {
        _ = new BgfxShaderSourceFrontend();
        using var fixture = new Fixture();
        using var registry = new ShaderSourceFrontendRegistry(fixture.types);
        Assert.Contains("tests.registry.language", registry.languageIDs);
        fixture.registry.conflict = true;
        try
        {
            Assert.ThrowsAny<ArgumentException>(fixture.modules.Rebuild);
        }
        finally
        {
            fixture.registry.conflict = false;
        }
        Assert.Contains("tests.registry.language", registry.languageIDs);
        Assert.Equal(1, fixture.registry.created - fixture.registry.disposed);
    }

    private sealed class NoIncludes : IShaderSourceResolver
    {
        public ShaderSourceFile ReadInclude(
            string includingFile,
            string include
        ) => throw new FileNotFoundException(include);
    }

    private sealed class Fixture : IDisposable
    {
        internal Fixture()
        {
            this.modules = new ModuleHost(
                new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderSourceFrontendRegistryTests).Assembly)}
            );
            this.types = new TypeCatalog(modules, new ProbeTypeCatalogSource(registry.Bind));
        }

        public void Dispose()
        {
            using ModuleHost owner = modules;
            types.Dispose();
        }

        internal RegistryObservations registry { get; } = new();
        internal ModuleHost modules { get; }
        internal TypeCatalog types { get; }
    }
}
