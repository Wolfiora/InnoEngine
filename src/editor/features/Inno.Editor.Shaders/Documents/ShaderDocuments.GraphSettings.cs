using System;
using Inno.Core.Graphs;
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
        => (ShaderGraphDocument.ReadDefinition(graph, m_serialization, context).name,
            ShaderGraphDocument.ReadTarget(graph, m_serialization, context));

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
        ShaderDefinition definition = ShaderGraphDocument.ReadDefinition(graph, m_serialization, context);
        definition.name = name;
        graph.SetMetadata(
            ShaderGraphDocument.C_DEFINITION_KEY,
            ShaderGraphDocument.Encode(m_serialization.Serialize(definition, context), m_serialization, context)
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
        ShaderGraphDocument.SetTarget(graph, targetID, m_serialization, context);
    }
}
