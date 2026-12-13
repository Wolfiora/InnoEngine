using System;
using Inno.Core.Collections;
using Inno.Core.Mathematics;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Reads the program name and target assignment from a detached Shader graph.
    /// </summary>
    /// <param name="graph">
    /// Graph from the workspace snapshot.
    /// </param>
    /// <returns>
    /// The program name and target identity. An empty target selects explicit stages.
    /// </returns>
    [ScriptingApiIgnore]
    public (string name, string targetID) ReadGraphSettings(GraphDocument graph)
        => (m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context).name,
            m_shaderGraphDocument.ReadTarget(graph, m_serialization, context));

    /// <summary>
    /// Reads the authored color property default referenced by a stage input.
    /// </summary>
    /// <param name="graph">
    /// Detached graph containing the node and property declaration.
    /// </param>
    /// <param name="nodeID">
    /// Stable identity of the stage input node.
    /// </param>
    /// <returns>
    /// The RGBA default, or null when the node does not reference a color property.
    /// </returns>
    [ScriptingApiIgnore]
    public Vector4? ReadColorDefault(
        GraphDocument graph,
        GraphNodeID nodeID
    ) => ResolveColorProperty(graph, nodeID) is { } property
         ? property.definition.properties[property.index].defaultValue.vector
         : null;

    /// <summary>
    /// Changes the declared color default on a detached graph candidate, without applying or saving it.
    /// </summary>
    /// <param name="graph">
    /// Detached graph to edit.
    /// </param>
    /// <param name="nodeID">
    /// Stable identity of the stage input node.
    /// </param>
    /// <param name="color">
    /// New normalized RGBA color.
    /// </param>
    [ScriptingApiIgnore]
    public void WriteColorDefault(
        GraphDocument graph,
        GraphNodeID nodeID,
        Color color
    ) {
        if (ResolveColorProperty(graph, nodeID) is not { } property)
        {
            return;
        }
        ShaderDefinition definition = property.definition;
        MaterialValue next = MaterialValue.FromColor(color);
        if (definition.properties[property.index].defaultValue.vector.Equals(next.vector))
        {
            return;
        }
        definition.properties[property.index].defaultValue = next;
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
    }

    /// <summary>
    /// Sets the program name on a caller-owned graph candidate without applying it to the source.
    /// </summary>
    /// <param name="graph">
    /// Detached graph candidate.
    /// </param>
    /// <param name="name">
    /// Nonblank artist-facing name. The asset path is independent of this name.
    /// </param>
    [ScriptingApiIgnore]
    public void WriteGraphName(
        GraphDocument graph,
        string name
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        definition.name = name;
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
        );
    }

    /// <summary>
    /// Sets the target on a caller-owned program graph candidate without applying it to the source.
    /// </summary>
    /// <param name="graph">
    /// Detached program graph candidate.
    /// </param>
    /// <param name="targetID">
    /// Stable target identity from the active registry. An empty identity selects explicit stages.
    /// </param>
    [ScriptingApiIgnore]
    public void WriteGraphTarget(
        GraphDocument graph,
        string targetID
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        if (ShaderGraphNodes.IsNodeGraph(graph))
        {
            throw new InvalidOperationException("A graph-authored node cannot select a Shader Target.");
        }
        m_shaderGraphDocument.SetTarget(graph, targetID, m_serialization, context);
    }

    private (ShaderDefinition definition, int index)? ResolveColorProperty(
        GraphDocument graph,
        GraphNodeID nodeID
    ) {
        if (
            graph.FindNode(nodeID) is not { definitionID: "inno.shader.stage-input" } node
            || !graph.metadata.ContainsKey(ShaderGraphDocument.DEFINITION_KEY)
            || ReadNodeValue<ShaderGraphInputSettings?>(node, ShaderGraphDocument.SETTINGS_KEY, null)
                is not { kind: ShaderIrInputKind.Uniform, type.id: "float4" } input
        ) {
            return null;
        }
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        int index = Array.FindIndex(
            definition.properties ?? [],
            property => property.type == ShaderPropertyType.Color && property.id.value == input.id
        );
        return index < 0 ? null : (definition, index);
    }
}
