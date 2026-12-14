using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;
using Inno.Testing.Content;

namespace Inno.Rendering.Runtime.Tests;

public sealed class ContentRenderTargetArtifactProviderTests : IDisposable
{
    private readonly RenderTargetArtifactPath m_renderTargetArtifactPath = new();

    private readonly string m_root = Path.Combine(
        Path.GetTempPath(),
        "InnoRenderTargetArtifactProviderTests",
        Guid.NewGuid().ToString("N")
    );

    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;

    public ContentRenderTargetArtifactProviderTests()
    {
        m_modules = new(new ModuleHostOptions()
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(ContentRenderTargetArtifactProviderTests).Assembly)
        });
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
    }

    [Fact]
    public void TextureTargetArtifactLoadsWithoutAnyAuthoringSourceMount()
    {
        Directory.CreateDirectory(m_root);
        var identities = new IdentityAllocator();
        var texture = new TextureAsset(1, 1, TextureColorSpace.Srgb, "png");
        Guid persistentID = Guid.NewGuid();
        identities.InitializePersistentIdentity(texture, persistentID);
        RenderTextureArtifactReference reference = texture.GetTextureArtifactReference();
        string artifactPath = Path.Combine(m_root, m_renderTargetArtifactPath.GetTexturePath(reference));
        Directory.CreateDirectory(Path.GetDirectoryName(artifactPath)!);
        byte[] expected = [0xAB, 0x4B, 0x54, 0x58];
        File.WriteAllBytes(artifactPath, expected);
        using ContentTestStore content = ContentTestStore.FromDirectory(m_root);
        var provider = new ContentRenderTargetArtifactProvider(content, m_serialization, SerializationContext.empty);

        RenderTargetArtifactStatus status = provider.GetTextureArtifact(reference, out ReadOnlyMemory<byte> artifact);

        Assert.Equal(RenderTargetArtifactStatus.Ready, status);
        Assert.Equal(expected, artifact.ToArray());
        Assert.False(Directory.Exists(Path.Combine(m_root, "Sources")));
    }

    [Fact]
    public void MissingDeployedTextureArtifactIsReportedAsUnavailable()
    {
        Directory.CreateDirectory(m_root);
        var identities = new IdentityAllocator();
        var texture = new TextureAsset(1, 1, TextureColorSpace.Linear, "png");
        identities.InitializePersistentIdentity(texture, Guid.NewGuid());
        RenderTextureArtifactReference reference = texture.GetTextureArtifactReference();
        using ContentTestStore content = ContentTestStore.FromDirectory(m_root);
        var provider = new ContentRenderTargetArtifactProvider(content, m_serialization, SerializationContext.empty);

        RenderTargetArtifactStatus status = provider.GetTextureArtifact(reference, out ReadOnlyMemory<byte> artifact);

        Assert.Equal(RenderTargetArtifactStatus.Unavailable, status);
        Assert.True(artifact.IsEmpty);
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }
}
