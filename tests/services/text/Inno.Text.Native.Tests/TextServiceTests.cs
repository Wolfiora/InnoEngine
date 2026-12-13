using System;
using System.IO;
using System.Reflection;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Text.FreeTypeHarfBuzz;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Text.Assets;

namespace Inno.Text.Native.Tests;

public sealed class TextServiceTests : IDisposable
{
    private readonly FontMetadataCodec m_fontMetadataCodec = new();

    private readonly DiagnosticHub m_diagnostics = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly string m_root;
    private readonly string m_assets;
    private readonly string m_library;
    private readonly LogRouter m_logs = new();
    private readonly ModuleHost m_modules;
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;

    public TextServiceTests()
    {
        m_root = Path.Combine(Path.GetTempPath(), "InnoTextTests", Guid.NewGuid().ToString("N"));
        m_assets = Path.Combine(m_root, "Assets");
        m_library = Path.Combine(m_root, "Library");
        Directory.CreateDirectory(m_assets);
        m_identityScope = m_identities.EnterScope();
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(TextServiceTests).Assembly)
        });
        _ = Assembly.Load("Inno.Text.Assets");
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        m_types.Rebuild();
    }

    [Fact]
    public void MetadataCodecRoundTripsAndRejectsCorruption()
    {
        var expected = new FontMetadata(3, 4096);

        Assert.Equal(expected, m_fontMetadataCodec.Decode(m_fontMetadataCodec.Encode(expected)));
        Assert.Throws<InvalidOperationException>(() => m_fontMetadataCodec.Decode([1, 2, 3]));
    }

    [Fact]
    public void ImporterPublishesMetadataAndSeparateEncodedFont()
    {
        byte[] source = File.ReadAllBytes(FontPath());
        File.WriteAllBytes(Path.Combine(m_assets, "Interface.ttf"), source);
        using AssetLoader loader = CreateLoader();

        FontAsset font = Assert.IsType<FontAsset>(loader.Load(new AssetPath(new AssetSourceID(), "Interface.ttf"), typeof(FontAsset)));

        Assert.Equal(1, font.metadata!.Value.faceCount);
        Assert.Equal(source.Length, font.metadata.Value.encodedByteLength);
        Assert.True(loader.TryGetArtifact(font.identity.persistentID, "font-data", out AssetArtifactInfo? data));
        Assert.NotNull(data);
        using ArtifactLease encoded = loader.AcquireArtifact(font.identity.persistentID, "font-data");
        Assert.Equal(source, encoded.ReadAllBytes());
    }

    [Fact]
    public void FontHandlesCannotAliasAcrossOverlappingOrReopenedSessions()
    {
        byte[] data = File.ReadAllBytes(FontPath());
        TextFontHandle retired;
        using (var first = new FreeTypeHarfBuzzTextBackend())
        using (var second = new FreeTypeHarfBuzzTextBackend())
        {
            retired = first.LoadFont(data, 0);
            TextFontHandle active = second.LoadFont(data, 0);
            Assert.NotEqual(retired, active);
            Assert.Throws<InvalidOperationException>(() => second.ReleaseFont(retired));
            first.Dispose();
            Assert.Throws<ObjectDisposedException>(() => first.ReleaseFont(retired));
            Assert.Throws<InvalidOperationException>(() => second.Rasterize(retired, 1, 16f));
            TextLayout layout = second.Shape(active, "active", new TextStyle(16f), TextShapingOptions.automatic);
            Assert.NotEmpty(layout.glyphs);
            second.ReleaseFont(active);
            Assert.Throws<InvalidOperationException>(() => second.ReleaseFont(active));
        }

        using var reopened = new FreeTypeHarfBuzzTextBackend();
        TextFontHandle current = reopened.LoadFont(data, 0);
        Assert.Throws<InvalidOperationException>(
            () =>
                reopened.Shape(retired, "stale", new TextStyle(16f), TextShapingOptions.automatic)
        );
        reopened.ReleaseFont(current);
    }

    [Fact]
    public void NativeBackendShapesAndRasterizesUnicodeText()
    {
        using var backend = new FreeTypeHarfBuzzTextBackend();
        TextFontHandle font = backend.LoadFont(File.ReadAllBytes(FontPath()), 0);

        TextLayout layout = backend.Shape(font, "Hello, UI!", new TextStyle(28f), new TextShapingOptions());

        Assert.NotEmpty(layout.glyphs);
        Assert.True(layout.width > 0f);
        Assert.True(layout.metrics.lineHeight > 0f);
        GlyphBitmap bitmap = backend.Rasterize(font, layout.glyphs[0].glyphID, 28f);
        Assert.True(bitmap.width > 0);
        Assert.True(bitmap.height > 0);
        Assert.Equal(bitmap.width * bitmap.height, bitmap.pixels.Length);
        backend.ReleaseFont(font);
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_identityScope.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    private AssetLoader CreateLoader()
        => new(m_types, m_serialization, m_identities, m_diagnostics, m_logs, m_assets, m_library);

    private static string FontPath() => Path.Combine(AppContext.BaseDirectory, "TestData", "LatoLatin-Regular.ttf");
}
