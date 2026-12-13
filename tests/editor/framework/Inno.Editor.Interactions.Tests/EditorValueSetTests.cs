using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Editor.Interactions.Tests;

public sealed class EditorValueSetTests
{
    private readonly EditorValueCodec m_editorValueCodec = new();

    [Theory]
    [InlineData(typeof(HashSet<string>))]
    [InlineData(typeof(ISet<string>))]
    [InlineData(typeof(IReadOnlySet<string>))]
    [InlineData(typeof(ImmutableHashSet<string>))]
    [InlineData(typeof(IImmutableSet<string>))]
    public void SetContractRejectsDuplicates(Type type)
    {
        using var modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EditorValueSetTests).Assembly) }
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());

        Assert.Equal(EditorActionValueKind.Set, m_editorValueCodec.Describe(type, serialization)[0].kind);
        IReadOnlySet<string> set = Assert.IsAssignableFrom<IReadOnlySet<string>>(
            m_editorValueCodec.ReadJson("""["A","B"]""", type, serialization)
        );
        Assert.True(set.SetEquals(["A", "B"]));
        Assert.Throws<ArgumentException>(() => m_editorValueCodec.ReadJson("""["A","A"]""", type, serialization));

        Assert.Equal(EditorActionValueKind.Sequence, m_editorValueCodec.Describe(typeof(List<string>), serialization)[0].kind);
        List<string> list = Assert.IsType<List<string>>(m_editorValueCodec.ReadJson("""["A","A"]""", typeof(List<string>), serialization));
        Assert.Equal(["A", "A"], list);

        const string DUPLICATE_NAMES = """[{"name":"A","weight":1},{"name":"A","weight":2}]""";
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => m_editorValueCodec.ReadJson(DUPLICATE_NAMES, typeof(HashSet<NamedItem>), serialization)
        );
        Assert.Contains("duplicate names", error.Message, StringComparison.Ordinal);
        HashSet<NamedItem> distinct = Assert.IsType<HashSet<NamedItem>>(
            m_editorValueCodec.ReadJson("""[{"name":"A","weight":1},{"name":"B","weight":2}]""", typeof(HashSet<NamedItem>), serialization)
        );
        Assert.Equal(2, distinct.Count);
    }

    private sealed class NamedItem : ISerializable
    {
        [SerializableProperty]
        public string name { get; set; } = string.Empty;

        [SerializableProperty]
        public float weight { get; set; }
    }
}
