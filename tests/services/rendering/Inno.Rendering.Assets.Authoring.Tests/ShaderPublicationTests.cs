using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;
using Inno.Rendering.Shaders;

namespace Inno.Rendering.Assets.Authoring.Tests;

[Collection("Rendering assets serialization")]
public sealed class ShaderPublicationTests : IDisposable
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();

    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;

    public ShaderPublicationTests()
    {
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderPublicationTests).Assembly)
        });
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
    }

    [Fact]
    public void ShaderCommitDetachesEveryNestedDeclarationOnInputAndOutput()
    {
        ShaderDefinition source = CreateDefinition();
        var shader = new ShaderAsset();
        shader.SetDefinition(source, m_serialization, SerializationContext.empty);
        byte[] committed = m_serialization.Encode(writer => writer.WriteProperties(shader));

        Mutate(source);
        AssertOriginal(shader.definition!);
        Mutate(shader.definition!);
        AssertOriginal(shader.definition!);
        Assert.Equal(committed, m_serialization.Encode(writer => writer.WriteProperties(shader)));

        var restored = new ShaderAsset();
        m_serialization.Decode(committed, reader =>
        {
            reader.RestoreProperties(restored);
            return 0;
        });
        Mutate(restored.definition!);
        AssertOriginal(restored.definition!);
    }

    [Fact]
    public void FailedShaderCommitPreservesThePreviousDefinitionAndSerializedState()
    {
        var shader = new ShaderAsset();
        shader.SetDefinition(CreateDefinition(), m_serialization, SerializationContext.empty);
        byte[] committed = m_serialization.Encode(writer => writer.WriteProperties(shader));
        ShaderDefinition invalid = CreateDefinition();
        invalid.properties = null!;

        Assert.Throws<ArgumentException>(() => shader.SetDefinition(invalid, m_serialization, SerializationContext.empty));

        AssertOriginal(shader.definition!);
        Assert.Equal(committed, m_serialization.Encode(writer => writer.WriteProperties(shader)));
    }

    [Fact]
    public void ShaderGraphRetainsCanonicalInputWhenTheAuthoringDefinitionIsEdited()
    {
        ShaderDefinition definition = CreateDefinition();
        GraphDocument graph = m_shaderGraphDocument.Create(definition, m_serialization, SerializationContext.empty);
        byte[] committed = m_shaderGraphArtifact.Encode(graph, new Dictionary<GraphNodeID, byte[]>(), m_serialization);

        Mutate(definition);
        Mutate(m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty));
        AssertOriginal(m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty));
        Assert.Equal(committed, m_shaderGraphArtifact.Encode(graph, new Dictionary<GraphNodeID, byte[]>(), m_serialization));
        GraphDocument restored = m_shaderGraphArtifact.ReadDocument(committed, m_serialization);
        Mutate(m_shaderGraphDocument.ReadDefinition(restored, m_serialization, SerializationContext.empty));
        AssertOriginal(m_shaderGraphDocument.ReadDefinition(restored, m_serialization, SerializationContext.empty));
    }

    [Fact]
    public void MaterialSelectionAndResolvedPassDoNotPublishTheirMetadataArrays()
    {
        ShaderDefinition definition = CreateDefinition();
        var resolution = new MaterialPassResolution(definition.techniques[0], definition.passes[0]);
        RenderMaterialPass materialPass = MaterialProvider.Capture(definition.passes[0]);

        Mutate(definition);
        resolution.technique.passes[0] = new ShaderTechniquePass(new ShaderPassRoleID("other"), "other");
        resolution.pass.metadata[0] = new ShaderMetadataEntry("sort", "changed");
        materialPass.definition.metadata[0] = new ShaderMetadataEntry("sort", "changed");

        Assert.Equal("draw", resolution.technique.passes[0].role.value);
        Assert.Equal("main", resolution.technique.passes[0].passName);
        Assert.Equal("opaque", resolution.pass.metadata[0].value);
        Assert.Equal("opaque", materialPass.definition.metadata[0].value);
    }

    private static ShaderDefinition CreateDefinition()
        => new(
            "Original",
            [new ShaderPropertyDefinition(
                new ShaderPropertyID("value"),
                "Value",
                ShaderPropertyType.Float,
                ShaderStage.Fragment,
                MaterialValue.FromFloat(1)
            )],
            [new ShaderKeywordDefinition("quality", ["high"])],
            [new ShaderPassDefinition(
                "main",
                ShaderProgramKind.Raster,
                metadata: [new ShaderMetadataEntry("sort", "opaque")]
            )],
            [new ShaderTechniqueDefinition(
                new ShaderTechniqueID("default"),
                new ShaderContractID("test.draw"),
                [new ShaderTechniquePass(new ShaderPassRoleID("draw"), "main")]
            )]
        );

    private static void Mutate(ShaderDefinition definition)
    {
        definition.name = "Changed";
        definition.properties[0].displayName = "Changed";
        definition.keywords[0].options[0] = "low";
        definition.passes[0].metadata[0] = new ShaderMetadataEntry("sort", "changed");
        definition.techniques[0].passes[0] = new ShaderTechniquePass(new ShaderPassRoleID("other"), "other");
    }

    private static void AssertOriginal(ShaderDefinition definition)
    {
        Assert.Equal("Original", definition.name);
        Assert.Equal("Value", definition.properties[0].displayName);
        Assert.Equal("high", definition.keywords[0].options[0]);
        Assert.Equal("opaque", definition.passes[0].metadata[0].value);
        Assert.Equal("draw", definition.techniques[0].passes[0].role.value);
        Assert.Equal("main", definition.techniques[0].passes[0].passName);
    }

    private sealed class MaterialProvider : RenderResourceProvider
    {
        internal static RenderMaterialPass Capture(ShaderPassDefinition definition)
            => CreateMaterialPass(definition, default, default, []);
    }
}
