using System;
using System.Collections.Generic;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions.Tests;

public sealed class EditorValueInspectionTests
{
    private readonly EditorValueCodec m_editorValueCodec = new();

    [Fact]
    public void MapCaptionsUseEachLiveKeyAndKeepEncodableHiddenEntries()
    {
        using var modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorValueInspectionTests).Assembly) }
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        var source = new Dictionary<string, Dictionary<Key, int>>
        {
            ["a/b"] = new() { [new Key { id = 5, caption = "First" }] = 10 },
            ["b"] = new() { [new Key { id = 5, caption = "Second" }] = 20, [new Key { id = 2 }] = 30 }
        };

        EditorValueInspection inspection = m_editorValueCodec.InspectValue(source, source.GetType(), serialization);

        Assert.True(inspection.isComplete);
        Assert.Equal(m_editorValueCodec.WriteJson(source, source.GetType(), serialization), inspection.json);
        Assert.Equal("First", inspection.mapKeyCaptions["/a~1b/{\"id\":5}"]);
        Assert.Equal("Second", inspection.mapKeyCaptions["/b/{\"id\":5}"]);
        Assert.Null(inspection.mapKeyCaptions["/b/{\"id\":2}"]);
        Assert.IsType<Dictionary<string, Dictionary<Key, int>>>(
            m_editorValueCodec.ReadJson(inspection.json, source.GetType(), serialization)
        );
    }

    [Fact]
    public void UnsupportedMapValuesAreOmittedAndTheProjectionIsIncomplete()
    {
        using var modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorValueInspectionTests).Assembly) }
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        var source = new Dictionary<string, AnnotatedOnly> { ["Skipped"] = new() };

        Assert.Equal(EditorActionValueKind.Opaque, m_editorValueCodec.Describe(typeof(AnnotatedOnly), serialization)[0].kind);
        EditorValueInspection inspection = m_editorValueCodec.InspectValue(source, source.GetType(), serialization);
        Assert.False(inspection.isComplete);
        Assert.Equal("{}", inspection.json);
    }

    private struct Key
    {
        [SerializableProperty]
        public int id { get; set; }

        public override readonly string ToString() => caption ?? throw new InvalidOperationException("Key caption unavailable.");

        internal string? caption { get; set; }
    }

    private sealed class AnnotatedOnly
    {
        [SerializableProperty]
        public int value { get; set; }
    }
}
