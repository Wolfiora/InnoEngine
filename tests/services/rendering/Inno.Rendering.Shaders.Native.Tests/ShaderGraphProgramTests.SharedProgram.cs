using System;
using System.Linq;
using Xunit;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed partial class ShaderGraphProgramTests
{
    [Fact]
    public void FivePassStatesReferenceTheSameLoweredStageInstances()
    {
        GraphDocument graph = SharedGraph();
        ShaderGraphProgramResult result = Lower(graph);
        Assert.True(result.succeeded, string.Join("\n", result.diagnostics.Select(static value => value.message)));
        Assert.Equal(5, result.passes.Count);
        Assert.Equal(Template().nodes.Count, graph.nodes.Count);
        foreach (ShaderGraphPass pass in result.passes.Skip(1))
        {
            Assert.Same(result.passes[0].stages[0], pass.stages[0]);
            Assert.Same(result.passes[0].stages[1], pass.stages[1]);
        }
    }

    [Fact]
    public void RemovingOnePassKeepsSharedNodesAndRemovingLastPassReleasesItsParameters()
    {
        GraphDocument original = SharedGraph();
        GraphDocument changed = m_shaderGraphPrograms.RemovePass(original, "Main", m_serialization, SerializationContext.empty);
        Assert.Equal(original.nodes.Count, changed.nodes.Count);
        Assert.True(Lower(changed).succeeded);
        Assert.Equal(5, m_shaderGraphPrograms.Read(original, m_serialization, SerializationContext.empty).Length);
        foreach (string pass in new[] { "Premultiplied", "Additive", "Multiply", "Opaque" })
        {
            changed = m_shaderGraphPrograms.RemovePass(changed, pass, m_serialization, SerializationContext.empty);
        }
        Assert.Empty(changed.nodes);
        Assert.Empty(changed.edges);
        Assert.Empty(m_shaderGraphDocument.ReadDefinition(changed, m_serialization, SerializationContext.empty).properties);
        Assert.Empty(m_shaderGraphPrograms.Read(changed, m_serialization, SerializationContext.empty));
    }

    [Fact]
    public void RemovingAnOutputRemovesEveryAffectedPassAndItsNowUnreferencedStagePair()
    {
        GraphDocument original = SharedGraph();
        GraphDocument changed = m_shaderGraphBindings.RemoveNodes(
            original,
            [new GraphNodeID("fragment")],
            m_serialization,
            SerializationContext.empty
        );
        Assert.Null(changed.FindNode(new GraphNodeID("vertex")));
        Assert.Null(changed.FindNode(new GraphNodeID("fragment")));
        Assert.Empty(m_shaderGraphPrograms.Read(changed, m_serialization, SerializationContext.empty));
        Assert.Empty(m_shaderGraphDocument.ReadDefinition(changed, m_serialization, SerializationContext.empty).passes);
        Assert.Empty(changed.nodes);
    }

    [Fact]
    public void PastePreservesSharedProgramsAndTechniqueRolesWithNewIdentities()
    {
        GraphDocument graph = SharedGraph();
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        definition.techniques = [new ShaderTechniqueDefinition(
            new ShaderTechniqueID("surface"),
            new ShaderContractID("tests.surface"),
            definition.passes.Select(pass => new ShaderTechniquePass(new ShaderPassRoleID(pass.name.ToLowerInvariant()), pass.name))
        )];
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition), m_serialization, SerializationContext.empty)
        );
        byte[] original = m_graphCodec.Encode(graph, m_serialization);
        GraphDocument fragment = m_shaderGraphClipboard.Copy(
            graph,
            [new GraphNodeID("vertex"), new GraphNodeID("fragment")],
            m_serialization,
            SerializationContext.empty
        );
        ShaderGraphPasteResult pasted = m_shaderGraphClipboard.Paste(
            graph,
            fragment,
            true,
            null,
            m_serialization,
            SerializationContext.empty
        );
        Assert.Equal(original, m_graphCodec.Encode(graph, m_serialization));
        Assert.Equal(graph.nodes.Count * 2, pasted.document.nodes.Count);
        ShaderDefinition result = m_shaderGraphDocument.ReadDefinition(pasted.document, m_serialization, SerializationContext.empty);
        Assert.Equal(2, result.techniques.Length);
        Assert.NotEqual(result.techniques[0].id, result.techniques[1].id);
        Assert.All(result.techniques[1].passes, pass => Assert.EndsWith(" 2", pass.passName));
        Assert.Equal(
            2,
            m_shaderGraphPrograms.Read(pasted.document, m_serialization, SerializationContext.empty)
                .Where(program => program.pass.EndsWith(" 2", StringComparison.Ordinal))
                .SelectMany(program => program.stages)
                .Distinct()
                .Count()
        );
        Assert.True(Lower(pasted.document).succeeded);
    }

    [Fact]
    public void CopyAndPasteUnknownNodesPreserveTheirUnresolvedData()
    {
        var graph = new GraphDocument();
        var node = new GraphNodeRecord(new GraphNodeID("unknown"), "uninstalled.node");
        node.SetValue("payload", new GraphSerializedValue([1, 3, 5]));
        graph.AddNode(node);
        GraphDocument fragment = m_shaderGraphClipboard.Copy(graph, [node.id], m_serialization, SerializationContext.empty);
        ShaderGraphPasteResult pasted = m_shaderGraphClipboard.Paste(
            graph,
            fragment,
            true,
            null,
            m_serialization,
            SerializationContext.empty
        );
        Assert.Equal(2, pasted.document.nodes.Count);
        Assert.NotEqual(node.id, Assert.Single(pasted.insertedNodes));
        Assert.Equal(m_graphCodec.Encode(fragment, m_serialization), m_graphCodec.Encode(graph, m_serialization));
    }

    private GraphDocument SharedGraph()
    {
        GraphDocument graph = Template();
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        definition.passes = new[] { "Main", "Premultiplied", "Additive", "Multiply", "Opaque" }.Select(name =>
        {
            ShaderPassDefinition pass = definition.passes[0];
            pass.name = name;
            return pass;
        }).ToArray();
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition), m_serialization, SerializationContext.empty)
        );
        foreach (ShaderPassDefinition pass in definition.passes)
        {
            graph = m_shaderGraphPrograms.Bind(
                graph,
                pass.name,
                [new GraphNodeID("vertex"), new GraphNodeID("fragment")],
                m_serialization,
                SerializationContext.empty
            );
        }
        return graph;
    }
}
