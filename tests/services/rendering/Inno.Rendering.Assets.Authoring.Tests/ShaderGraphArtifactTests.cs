using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Rendering.Assets.Authoring.Tests;

[Collection("Rendering assets serialization")]
public sealed class ShaderGraphArtifactTests : IDisposable
{
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphBindings m_shaderGraphBindings = new();
    private readonly ShaderDefinitionValidator m_shaderDefinitionValidator = new();

    private readonly GraphDocumentCodec m_graphCodec = new();

    private readonly ModuleHost m_modules = new(
        new ModuleHostOptions() { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderGraphArtifactTests).Assembly)}
    );

    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;

    public ShaderGraphArtifactTests()
    {
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
    }

    [Theory]
    [InlineData("16182a41-f19b-5a28-a66f-5310360f8a32", "ArtifactData")]
    [InlineData("91d54277-1257-5bf0-904d-165e8092fe4a", "SourceData")]
    [InlineData("0e035881-9850-5f9c-8037-283168890d0d", "BundleData")]
    [InlineData("3c78ad4e-deb3-547b-984e-18de97667641", "FunctionData")]
    [InlineData("4f51d0e8-599b-5fd7-b4cc-4694fe18e922", "ImplementationData")]
    public void FrozenArtifactRecordsKeepTheirPersistentIdentitiesAfterOwnershipMoves(
        string stableID,
        string typeName
    ) {
        TypeRef record = Assert.Single(m_types.current.types, reference => reference.stableID == Guid.Parse(stableID));
        Assert.Equal(typeName, record.Resolve(m_types).Name);
    }

    [Fact]
    public void SemanticFingerprintIgnoresLayoutButIncludesPropertiesAndFrozenDependencies()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        string Hash(Dictionary<GraphNodeID, byte[]> sources)
            => m_shaderGraphArtifact.GetSemanticHash(m_shaderGraphArtifact.Encode(graph, sources, m_serialization), m_serialization);
        string initial = Hash([]);
        graph.nodes[0].position = new(1000, -500);
        graph.SetMetadata("inno.editor.groups", m_shaderGraphDocument.Encode("view-only", m_serialization, SerializationContext.empty));
        Assert.Equal(initial, Hash([]));
        Assert.NotEqual(initial, Hash(new Dictionary<GraphNodeID, byte[]>() { [new GraphNodeID("module")] = [1, 2, 3] }));
        graph.nodes[0].SetValue("semantic-property", m_shaderGraphDocument.Encode(7f, m_serialization, SerializationContext.empty));
        Assert.NotEqual(initial, Hash([]));
    }

    [Fact]
    public void ExpandedProgramCompilesWhileAuthoringExportRetainsTheSmallSourceGraph()
    {
        GraphDocument authored = m_shaderGraphDocument.Create(
            new ShaderDefinition("Surface", [], [], []),
            m_serialization,
            SerializationContext.empty
        );
        m_shaderGraphDocument.SetTarget(authored, "example.surface", m_serialization, SerializationContext.empty);
        GraphDocument expanded = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        byte[] bytes = m_shaderGraphArtifact.Encode(authored, new Dictionary<GraphNodeID, byte[]>(), m_serialization, expanded);
        using var nodes = new ShaderNodeCompilerRegistry(m_types);
        using var sources = new ShaderSourceFrontendRegistry(m_types);
        ShaderGraphProgramResult result = m_shaderGraphArtifact.Lower(
            bytes,
            "bgfx",
            nodes,
            sources,
            m_serialization,
            SerializationContext.empty
        );
        Assert.True(result.succeeded);
        Assert.Equal(
            m_graphCodec.Encode(authored, m_serialization),
            m_graphCodec.Encode(m_shaderGraphArtifact.ReadDocument(bytes, m_serialization), m_serialization)
        );
        string hash = m_shaderGraphArtifact.GetSemanticHash(bytes, m_serialization);
        expanded
            .FindNode(new GraphNodeID("color"))!
            .SetValue("semantic-value", m_shaderGraphDocument.Encode(3f, m_serialization, SerializationContext.empty));
        Assert.NotEqual(
            hash,
            m_shaderGraphArtifact.GetSemanticHash(
                m_shaderGraphArtifact.Encode(authored, new Dictionary<GraphNodeID, byte[]>(), m_serialization, expanded),
                m_serialization
            )
        );
    }

    [Fact]
    public void TemporarilyEmptyInputNameRetainsItsMaterialDefaultWhileTyping()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        GraphNodeRecord input = graph.FindNode(new GraphNodeID("color"))!;
        ShaderGraphInputSettings settings = m_shaderGraphDocument.Read(
            input,
            "settings",
            new ShaderGraphInputSettings(),
            m_serialization,
            SerializationContext.empty
        );
        settings.id = string.Empty;
        graph = m_shaderGraphBindings.ChangeInput(graph, input.id, settings, m_serialization, SerializationContext.empty);
        settings.id = "renamed-color";
        graph = m_shaderGraphBindings.ChangeInput(graph, input.id, settings, m_serialization, SerializationContext.empty);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        ShaderPropertyDefinition property = Assert.Single(definition.properties);
        Assert.Equal("renamed-color", property.id.value);
        Assert.Equal(1f, property.defaultValue.vector.x);
    }

    [Fact]
    public void GraphArtifactPreservesProviderOwnedContractAndRoleIdentifiers()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        definition.techniques = [new ShaderTechniqueDefinition(
            new ShaderTechniqueID("default"),
            new ShaderContractID("tests.surface"),
            [new ShaderTechniquePass(new ShaderPassRoleID("tests.draw"), "Main")]
        )];
        SetDefinition(graph, definition);
        byte[] bytes = m_shaderGraphArtifact.Encode(graph, new Dictionary<GraphNodeID, byte[]>(), m_serialization);
        GraphDocument restored = m_shaderGraphArtifact.ReadDocument(bytes, m_serialization);
        ShaderDefinition decoded = m_shaderGraphDocument.ReadDefinition(restored, m_serialization, SerializationContext.empty);
        Assert.DoesNotContain(m_shaderDefinitionValidator.Validate(decoded), static value => value.severity == DiagnosticSeverity.Error);
        Assert.Equal("tests.surface", Assert.Single(decoded.techniques).contract.value);
        Assert.Equal("tests.draw", Assert.Single(decoded.techniques[0].passes).role.value);
        Assert.Equal(m_graphCodec.Encode(graph, m_serialization), m_graphCodec.Encode(restored, m_serialization));
    }

    [Fact]
    public void GraphArtifactDetachesAuthoredDefinitionNodesAndConnections()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        byte[] committed = m_shaderGraphArtifact.Encode(graph, new Dictionary<GraphNodeID, byte[]>(), m_serialization);
        graph.RemoveNode(graph.nodes[0].id);
        GraphDocument restored = m_shaderGraphArtifact.ReadDocument(committed, m_serialization);
        byte[] original = m_graphCodec.Encode(restored, m_serialization);
        restored.nodes[0].position = new(123, 456);
        restored.nodes[0].SetValue("unavailable.extension", new GraphSerializedValue([1, 2, 3]));
        Assert.Equal(original, m_graphCodec.Encode(m_shaderGraphArtifact.ReadDocument(committed, m_serialization), m_serialization));
    }

    [Fact]
    public void GraphDefinitionPreservesPipelineOwnedStorageTextureContract()
    {
        var property = new ShaderPropertyDefinition(
            new ShaderPropertyID("outputImage"),
            "Output Image",
            ShaderPropertyType.Texture2D,
            ShaderStage.Compute,
            default,
            ShaderPropertyBindingKind.StorageTexture,
            RenderStorageAccess.ReadWrite,
            ShaderPropertyBindingOwner.RenderPass
        );
        var pass = new ShaderPassDefinition(
            "Compute",
            ShaderProgramKind.Compute,
            requiredFeatures: GraphicsCapability.Compute | GraphicsCapability.StorageTexture
        );
        var definition = new ShaderDefinition("Tests/Storage", [property], [], [pass]);
        GraphDocument graph = m_shaderGraphDocument.Create(definition, m_serialization, SerializationContext.empty);
        ShaderDefinition restored = m_shaderGraphDocument.ReadDefinition(
            m_graphCodec.Decode(m_graphCodec.Encode(graph, m_serialization), m_serialization),
            m_serialization,
            SerializationContext.empty
        );
        Assert.DoesNotContain(m_shaderDefinitionValidator.Validate(restored), static value => value.severity == DiagnosticSeverity.Error);
        ShaderPropertyDefinition binding = Assert.Single(restored.properties);
        Assert.Equal(ShaderPropertyBindingKind.StorageTexture, binding.bindingKind);
        Assert.Equal(RenderStorageAccess.ReadWrite, binding.storageAccess);
        Assert.Equal(ShaderPropertyBindingOwner.RenderPass, binding.bindingOwner);
        Assert.Equal(ShaderProgramKind.Compute, Assert.Single(restored.passes).programKind);
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
    }

    private void SetDefinition(
        GraphDocument graph,
        ShaderDefinition definition
    ) => graph.SetMetadata(
        ShaderGraphDocument.DEFINITION_KEY,
        m_shaderGraphDocument.Encode(m_serialization.Serialize(definition), m_serialization, SerializationContext.empty)
    );
}
