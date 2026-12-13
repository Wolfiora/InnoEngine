using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders.Native.Tests;

[Collection("Shader registry fault injection")]
public sealed class ShaderGraphInputDefaultTests : IDisposable
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphNodes m_shaderGraphNodes = new();

    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoShaderDefaults", Guid.NewGuid().ToString("N"));
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;

    public ShaderGraphInputDefaultTests()
    {
        m_modules = new(new ModuleHostOptions()
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderGraphInputDefaultTests).Assembly)
        });
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
    }

    [Fact]
    public void RequiredInputsRejectStoredDefaultsAndAcceptExplicitGraphConstants()
    {
        var graph = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("multiply"), "inno.shader.binary");
        var left = new GraphNodeRecord(new GraphNodeID("left"), "inno.shader.constant");
        var right = new GraphNodeRecord(new GraphNodeID("right"), "inno.shader.constant");
        graph.AddNode(node);
        graph.AddNode(left);
        graph.AddNode(right);
        Set(node, "type", "float");
        Set(node, "operation", "multiply");
        ShaderGraphLiteral value = ShaderGraphLiteral.Zero(ShaderSourceType.Atomic("float"));
        value.scalarBits = [0x3F80_0000];
        Set(node, ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "left", value);
        Set(node, ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "right", value);
        GraphDocument restored = m_graphCodec.Decode(m_graphCodec.Encode(graph, m_serialization), m_serialization);
        var catalog = new ShaderNodeCompilerCatalog([new ShaderBinaryNodeCompiler(), new ShaderConstantNodeCompiler()]);
        ShaderGraphLoweringResult missing = Lower(restored, catalog);
        Assert.Equal(2, missing.diagnostics.Count(value => value.code == "SHADER_GRAPH_INPUT_REQUIRED"));

        restored.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("left-edge"),
                new GraphEndpoint(left.id, new GraphPortID("value")),
                new GraphEndpoint(node.id, new GraphPortID("left"))
            )
        );
        restored.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("right-edge"),
                new GraphEndpoint(right.id, new GraphPortID("value")),
                new GraphEndpoint(node.id, new GraphPortID("right"))
            )
        );
        ShaderGraphLoweringResult result = Lower(restored, catalog);
        Assert.True(result.succeeded, string.Join("\n", result.diagnostics.Select(value => value.message)));
        Assert.Equal(3, restored.nodes.Count);
        Assert.Equal(2, restored.edges.Count);
        Assert.Contains(result.block!.instructions, value => value.operation == ShaderIrOperation.Multiply);
    }

    [Fact]
    public void ConnectedInputsIgnoreButRetainObsoleteStoredDefaults()
    {
        var graph = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("multiply"), "inno.shader.binary");
        var constant = new GraphNodeRecord(new GraphNodeID("source"), "inno.shader.constant");
        graph.AddNode(node);
        graph.AddNode(constant);
        Set(node, "type", "float");
        Set(node, ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "left", ShaderGraphLiteral.Zero(ShaderSourceType.Atomic("uint")));
        Set(node, ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "right", ShaderGraphLiteral.Zero(ShaderSourceType.Atomic("float")));
        var catalog = new ShaderNodeCompilerCatalog([new ShaderBinaryNodeCompiler(), new ShaderConstantNodeCompiler()]);
        Assert.Equal(2, Lower(graph, catalog).diagnostics.Count(value => value.code == "SHADER_GRAPH_INPUT_REQUIRED"));
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("connect-left"),
                new GraphEndpoint(constant.id, new GraphPortID("value")),
                new GraphEndpoint(node.id, new GraphPortID("left"))
            )
        );
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("connect-right"),
                new GraphEndpoint(constant.id, new GraphPortID("value")),
                new GraphEndpoint(node.id, new GraphPortID("right"))
            )
        );
        Assert.True(Lower(graph, catalog).succeeded);
        Assert.True(node.TryGetValue(ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "left", out _));
    }

    [Fact]
    public void AggregateDefaultsPreserveExactIntegerBitsAndRejectResourcesOrMalformedValues()
    {
        ShaderSourceType type = ShaderSourceType.Structure("Settings", [
            new ShaderSourceField("index", ShaderSourceType.Atomic("uint")),
            new ShaderSourceField("values", ShaderSourceType.ArrayOf(ShaderSourceType.Atomic("float3"), 2))
        ]);
        ShaderGraphLiteral value = ShaderGraphLiteral.Zero(type);
        Assert.Equal(7, value.scalarBits.Length);
        value.scalarBits[0] = uint.MaxValue;
        var builder = new ShaderIrBuilder();
        ShaderIrValue output = value.Emit(builder, type);
        Assert.Equal(
            uint.MaxValue,
            builder.Build(new Dictionary<string, ShaderIrValue> { ["value"] = output }).instructions[0].constantBits
        );
        Assert.Throws<NotSupportedException>(() => ShaderGraphLiteral.Zero(ShaderSourceType.Atomic("sampled-texture2d")));
        var boolean = new ShaderGraphLiteral { type = new() { id = "bool" }, scalarBits = [2] };
        Assert.Throws<InvalidOperationException>(() => boolean.Emit(new ShaderIrBuilder(), ShaderSourceType.Atomic("bool")));
        value.scalarBits = [0];
        Assert.Throws<InvalidOperationException>(() => value.Emit(new ShaderIrBuilder(), type));
    }

    [Fact]
    public void OptionalGraphNodeInputExpandsToTheRerouteInputDefault()
    {
        Guid sourceID = Guid.NewGuid();
        GraphDocument child = m_shaderGraphDocument.Create(
            new ShaderDefinition("Optional Node", [], [], []),
            m_serialization,
            SerializationContext.empty
        );
        m_shaderGraphNodes.WriteSettings(
            child,
            new ShaderGraphNodeSettings
            {
                displayName = "Optional Node",
                kind = ShaderGraphNodeKind.Function
            },
            m_serialization,
            SerializationContext.empty
        );
        var boundaryInput = new GraphNodeRecord(new GraphNodeID("node-inputs"), ShaderGraphNodes.INPUT_DEFINITION_ID);
        var boundaryOutput = new GraphNodeRecord(new GraphNodeID("node-outputs"), ShaderGraphNodes.OUTPUT_DEFINITION_ID);
        child.AddNode(boundaryInput);
        child.AddNode(boundaryOutput);
        var optional = new ShaderGraphNodePortDefinition
        {
            id = "offset",
            type = new() { id = "float3" },
            required = false
        };
        Set(boundaryInput, ShaderGraphDocument.SETTINGS_KEY, new ShaderGraphNodeInputSettings
        {
            ports = [optional]
        });
        Set(boundaryOutput, ShaderGraphDocument.SETTINGS_KEY, new ShaderGraphNodeOutputSettings
        {
            ports = [new ShaderGraphNodePortDefinition() { id = "value", type = new() { id = "float3" } }]
        });
        child.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("return"),
                new GraphEndpoint(boundaryInput.id, new GraphPortID("offset")),
                new GraphEndpoint(boundaryOutput.id, new GraphPortID("value"))
            )
        );

        GraphDocument parent = m_shaderGraphDocument.Create(
            new ShaderDefinition("Parent", [], [], []),
            m_serialization,
            SerializationContext.empty
        );
        var call = new GraphNodeRecord(new GraphNodeID("call"), ShaderGraphNodes.CALL_DEFINITION_ID);
        parent.AddNode(call);
        Set(call, "sourceId", sourceID);
        Set(call, "sourcePath", "Optional.ishader");
        Set(
            call,
            ShaderGraphNodes.INTERFACE_KEY,
            m_shaderGraphNodes.ReadInterface(child, m_serialization, SerializationContext.empty)
        );

        GraphDocument expanded = m_shaderGraphNodes.Expand(
            parent,
            (
                id,
                _
            ) => id == sourceID ? child : throw new InvalidOperationException(),
            m_serialization,
            SerializationContext.empty
        );
        GraphNodeRecord value = Assert.Single(expanded.nodes);
        Assert.Equal("inno.shader.reroute", value.definitionID);
        Assert.False(value.TryGetValue(ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "input", out _));
        Assert.False(value.TryGetValue(ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "value", out _));
    }

    [Fact]
    public void OptionalInputsCompileFromTypedZeroWithoutPersistedOverrides()
    {
        var graph = new GraphDocument();
        var reroute = new GraphNodeRecord(new GraphNodeID("optional"), "inno.shader.reroute");
        graph.AddNode(reroute);
        Set(reroute, "valueType", new ShaderGraphType { id = "float3" });

        var catalog = new ShaderNodeCompilerCatalog([new ShaderRerouteNodeCompiler()]);
        ShaderGraphLoweringResult result = catalog.Lower(
            new ShaderGraphLoweringRequest(
                graph,
                new Dictionary<string, GraphEndpoint>
                {
                    ["value"] = new(reroute.id, new GraphPortID("value"))
                },
                "test.optional-zero"
            ),
            m_serialization,
            SerializationContext.empty
        );

        Assert.True(result.succeeded, string.Join("\n", result.diagnostics.Select(value => value.message)));
        Assert.Empty(result.diagnostics);
        Assert.False(reroute.TryGetValue(ShaderGraphDocument.INPUT_DEFAULT_PREFIX + "input", out _));
    }

    [Fact]
    public void OptionalInputsRejectTypesThatCannotHaveAZeroValue()
    {
        var graph = new GraphDocument();
        var reroute = new GraphNodeRecord(new GraphNodeID("optional-resource"), "inno.shader.reroute");
        graph.AddNode(reroute);
        Set(reroute, "valueType", new ShaderGraphType { id = "sampled-texture2d" });

        var catalog = new ShaderNodeCompilerCatalog([new ShaderRerouteNodeCompiler()]);
        ShaderGraphLoweringResult result = catalog.Lower(
            new ShaderGraphLoweringRequest(
                graph,
                new Dictionary<string, GraphEndpoint>
                {
                    ["value"] = new(reroute.id, new GraphPortID("value"))
                },
                "test.optional-resource"
            ),
            m_serialization,
            SerializationContext.empty
        );

        ShaderGraphDiagnostic diagnostic = Assert.Single(result.diagnostics);
        Assert.Equal("SHADER_GRAPH_OPTIONAL_TYPE", diagnostic.code);
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        if (Directory.Exists(m_root)) Directory.Delete(m_root, true);
    }

    private ShaderGraphLoweringResult Lower(
        GraphDocument graph,
        ShaderNodeCompilerCatalog catalog
    ) => catalog.Lower(
        new ShaderGraphLoweringRequest(
            graph,
            new Dictionary<string, GraphEndpoint> { ["value"] = new(new GraphNodeID("multiply"), new GraphPortID("value")) },
            "test.defaults"
        ),
        m_serialization,
        SerializationContext.empty
    );

    private void Set<T>(
        GraphNodeRecord node,
        string key,
        T value
    ) => node.SetValue(key, m_shaderGraphDocument.Encode(value, m_serialization, SerializationContext.empty));
}
