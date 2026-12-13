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

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed partial class ShaderGraphProgramTests : IDisposable
{
    private readonly ShaderGraphPrograms m_shaderGraphPrograms = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphBindings m_shaderGraphBindings = new();
    private readonly ShaderGraphClipboard m_shaderGraphClipboard = new();
    private readonly ShaderDefinitionValidator m_shaderDefinitionValidator = new();
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();

    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "ShaderProgramTests", Guid.NewGuid().ToString("N"));
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly ShaderNodeCompilerRegistry m_nodes;

    public ShaderGraphProgramTests()
    {
        m_modules = new(
            new ModuleHostOptions() { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderGraphProgramTests).Assembly)}
        );
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
        m_nodes = new(m_types);
    }

    [Fact]
    public void NativeGraphRoundTripPreservesTheOnlyRasterCreationTemplate()
    {
        GraphDocument graph = Template();
        byte[] bytes = m_graphCodec.Encode(graph, m_serialization);
        GraphDocument restored = m_graphCodec.Decode(bytes, m_serialization);
        Assert.Equal(bytes, m_graphCodec.Encode(restored, m_serialization));
        ShaderGraphProgramResult result = Lower(restored);
        Assert.True(result.succeeded, string.Join("\n", result.diagnostics.Select(static value => value.message)));
        Assert.Equal(
            new[] { ShaderStage.Vertex, ShaderStage.Fragment },
            Assert.Single(result.passes).stages.Select(static value => value.stage)
        );
    }

    [Fact]
    public void MissingStageOrOutputIsRejectedWithoutDeletingUnfinishedGraphRecords()
    {
        GraphDocument graph = Template();
        GraphNodeRecord output = graph.nodes.Single(static value => value.id.value == "fragment");
        graph.RemoveNode(output.id);
        byte[] before = m_graphCodec.Encode(graph, m_serialization);
        Assert.False(Lower(graph).succeeded);
        Assert.Equal(before, m_graphCodec.Encode(graph, m_serialization));
        GraphDocument unconnected = Template();
        unconnected.RemoveEdge(unconnected.edges.First().id);
        Assert.False(Lower(unconnected).succeeded);
    }

    [Fact]
    public void NewCompilerRetainsPropertyPassKeywordTechniqueAndStageValidation()
    {
        GraphDocument graph = Template();
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        ShaderPropertyDefinition property = definition.properties[0];
        property.stages = ShaderStage.None;
        definition.properties = [property, property];
        definition.passes = [definition.passes[0], definition.passes[0]];
        definition.keywords = [new ShaderKeywordDefinition("quality", ["low", "low"])];
        definition.techniques = [new ShaderTechniqueDefinition(
            new ShaderTechniqueID("surface"),
            new ShaderContractID("arbitrary.render-model"),
            [new ShaderTechniquePass(new ShaderPassRoleID("forward"), "absent")]
        )];
        string[] codes = m_shaderDefinitionValidator.Validate(definition)
            .Where(static value => value.severity == DiagnosticSeverity.Error)
            .Select(static value => value.code)
            .ToArray();
        Assert.Contains("SHADER_DUPLICATE_PROPERTY", codes);
        Assert.Contains("SHADER_DUPLICATE_PASS", codes);
        Assert.Contains("SHADER_PROPERTY_STAGES_INVALID", codes);
        Assert.Contains("SHADER_DUPLICATE_KEYWORD_OPTION", codes);
        Assert.Contains("SHADER_UNKNOWN_TECHNIQUE_PASS", codes);
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition), m_serialization, SerializationContext.empty)
        );
        Assert.False(Lower(graph).succeeded);
    }

    [Fact]
    public void CapabilityValidationReportsUnsupportedPassWithoutMutatingTheDefinition()
    {
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(Template(), m_serialization, SerializationContext.empty);
        ShaderPassDefinition pass = definition.passes[0];
        pass.requiredFeatures = GraphicsCapability.Compute;
        definition.passes = [pass];
        RenderTextureFormat[] formats = Enum.GetValues<RenderTextureFormat>();
        var capabilities = new GraphicsCapabilities(
            GraphicsApi.noop,
            GraphicsCapability.None,
            new GraphicsLimits(64, 1, 4096, 0),
            formats,
            formats,
            formats,
            formats,
            false,
            false
        );
        Assert.Contains(m_shaderDefinitionValidator.Validate(definition, capabilities), static value => (
            value.code == "SHADER_CAPABILITY_UNAVAILABLE" && value.severity == DiagnosticSeverity.Warning
        ));
        Assert.Equal(GraphicsCapability.Compute, definition.passes[0].requiredFeatures);
    }

    [Fact]
    public void RenamingAnExposedInputAtomicallyChangesItsParameterAndPreservesTheDefault()
    {
        GraphDocument graph = Template();
        GraphNodeRecord color = graph.FindNode(new GraphNodeID("color"))!;
        ShaderGraphInputSettings input = m_shaderGraphDocument.Read(
            color,
            "settings",
            new ShaderGraphInputSettings(),
            m_serialization,
            SerializationContext.empty
        );
        input.id = "tint";
        GraphDocument changed = m_shaderGraphBindings.ChangeInput(graph, color.id, input, m_serialization, SerializationContext.empty);
        ShaderDefinition original = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        ShaderDefinition edited = m_shaderGraphDocument.ReadDefinition(changed, m_serialization, SerializationContext.empty);
        Assert.Equal("color", Assert.Single(original.properties).id.value);
        Assert.Equal("tint", Assert.Single(edited.properties).id.value);
        Assert.Equal(original.properties[0].defaultValue, edited.properties[0].defaultValue);
        Assert.True(Lower(changed).succeeded);
    }

    [Fact]
    public void PartiallyTypedInputRemainsSerializableInsteadOfDiscardingItsNodeOrEdges()
    {
        GraphDocument graph = Template();
        ShaderGraphInputSettings input = m_shaderGraphDocument.Read(
            graph.FindNode(new GraphNodeID("color"))!,
            "settings",
            new ShaderGraphInputSettings(),
            m_serialization,
            SerializationContext.empty
        );
        input.id = string.Empty;
        GraphDocument changed = m_shaderGraphBindings.ChangeInput(
            graph,
            new GraphNodeID("color"),
            input,
            m_serialization,
            SerializationContext.empty
        );
        Assert.Equal(graph.nodes.Count, changed.nodes.Count);
        Assert.Equal(graph.edges.Count, changed.edges.Count);
        Assert.False(Lower(changed).succeeded);
        Assert.NotEmpty(m_graphCodec.Encode(changed, m_serialization));
    }

    [Fact]
    public void RemovingLastParameterInputRemovesItsDeclarationWithoutMutatingTheOriginal()
    {
        GraphDocument graph = Template();
        byte[] before = m_graphCodec.Encode(graph, m_serialization);
        GraphDocument edited = m_shaderGraphBindings.RemoveNodes(
            graph,
            [new GraphNodeID("color")],
            m_serialization,
            SerializationContext.empty
        );
        Assert.Null(edited.FindNode(new GraphNodeID("color")));
        Assert.Empty(m_shaderGraphDocument.ReadDefinition(edited, m_serialization, SerializationContext.empty).properties);
        Assert.Equal(before, m_graphCodec.Encode(graph, m_serialization));
        Assert.DoesNotContain(edited.edges, edge => edge.output.nodeID.value == "color");
    }

    [Fact]
    public void RemovingOneSharedBindingPreservesItsDefaultAndRemainingStageVisibility()
    {
        GraphDocument graph = Template();
        var node = new GraphNodeRecord(new GraphNodeID("vertex-color"), "inno.shader.stage-input");
        node.SetValue("stage", m_shaderGraphDocument.Encode("vertex", m_serialization, SerializationContext.empty));
        graph.AddNode(node);
        var settings = new ShaderGraphInputSettings
        {
            id = "color",
            kind = ShaderIrInputKind.Uniform,
            type = new() { id = "float4" }
        };
        graph = m_shaderGraphBindings.ChangeInput(graph, node.id, settings, m_serialization, SerializationContext.empty);
        ShaderPropertyDefinition original = Assert.Single(
            m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty).properties
        );
        Assert.Equal(ShaderStage.Vertex | ShaderStage.Fragment, original.stages);
        GraphDocument edited = m_shaderGraphBindings.RemoveNodes(graph, [node.id], m_serialization, SerializationContext.empty);
        ShaderPropertyDefinition remaining = Assert.Single(
            m_shaderGraphDocument.ReadDefinition(edited, m_serialization, SerializationContext.empty).properties
        );
        Assert.Equal(ShaderStage.Fragment, remaining.stages);
        Assert.Equal(original.defaultValue, remaining.defaultValue);
        Assert.True(Lower(edited).succeeded);
    }

    [Fact]
    public void RemovingNodesFromAnIncompleteDocumentDoesNotRequireSuccessfulCompilation()
    {
        var graph = new GraphDocument();
        graph.AddNode(new GraphNodeRecord(new GraphNodeID("unknown"), "tests.uninstalled"));
        GraphDocument edited = m_shaderGraphBindings.RemoveNodes(
            graph,
            [new GraphNodeID("unknown")],
            m_serialization,
            SerializationContext.empty
        );
        Assert.Empty(edited.nodes);
        Assert.Single(graph.nodes);
    }

    public void Dispose()
    {
        m_nodes.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        if (Directory.Exists(m_root)) Directory.Delete(m_root, true);
    }

    private GraphDocument Template() => m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);

    private ShaderGraphProgramResult Lower(GraphDocument graph)
        => new ShaderGraphProgramCompiler(m_nodes).Lower(
            graph,
            "bgfx",
            new Dictionary<GraphNodeID, ShaderSourceModuleAnalysis>(),
            m_serialization,
            SerializationContext.empty
        );
}
