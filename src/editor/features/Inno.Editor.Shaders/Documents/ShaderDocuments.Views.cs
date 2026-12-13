using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Projects authored pass and stage scopes for navigation without compiling or changing the Shader.
    /// </summary>
    /// <param name="graph">
    /// A detached snapshot of the current Shader graph.
    /// </param>
    /// <returns>
    /// The valid scopes in declaration order, followed by stages without a pass.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<ShaderGraphView> ReadViews(GraphDocument graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (m_shaderGraphNodes.IsNodeGraph(graph))
        {
            return [];
        }

        ShaderPassDefinition[] passes = [];
        ShaderGraphPassProgram[] programs = [];
        try
        {
            passes = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, context).passes ?? [];
            programs = m_shaderGraphPrograms.Read(graph, m_serialization, context) ?? [];
        }
        catch (Exception exception) when (IsUnavailableLabel(exception))
        {
            // Stage nodes remain navigable when the pass references cannot be read.
        }

        ILookup<string, GraphNodeID> owned = graph.nodes.ToLookup(StageOwner, static node => node.id, StringComparer.Ordinal);
        Dictionary<string, ShaderGraphView> stages = graph.nodes
            .Where(static node => node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            .ToDictionary(
                static node => node.id.value,
                node => new ShaderGraphView(string.Empty, node.id, ReadStage(node), owned[node.id.value].ToFrozenSet()),
                StringComparer.Ordinal
            );
        List<ShaderGraphView> views = [];
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<string> passNames = passes.Select(static value => value.name)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal);
        foreach (string pass in passNames)
        {
            string[] ids = programs.Where(binding => binding.pass == pass && binding.stages is not null)
                .SelectMany(static binding => binding.stages)
                .Where(id => !string.IsNullOrEmpty(id) && stages.ContainsKey(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (ids.Length == 0)
            {
                continue;
            }
            views.Add(new ShaderGraphView(pass, null, ShaderStage.None, ids.SelectMany(id => stages[id].nodes).ToFrozenSet()));
            foreach (string id in ids)
            {
                ShaderGraphView stage = stages[id];
                views.Add(new ShaderGraphView(pass, stage.stageID, stage.stage, stage.nodes));
                assigned.Add(id);
            }
        }
        views.AddRange(stages.Where(pair => !assigned.Contains(pair.Key)).Select(static pair => pair.Value));
        return views.AsReadOnly();

        string StageOwner(GraphNodeRecord node)
        {
            if (node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            {
                return node.id.value;
            }
            try
            {
                return ReadNodeValue(node, ShaderGraphDocument.STAGE_KEY, string.Empty);
            }
            catch (Exception exception) when (IsUnavailableLabel(exception))
            {
                return string.Empty;
            }
        }

        ShaderStage ReadStage(GraphNodeRecord node)
        {
            try
            {
                ShaderStage stage = ReadNodeValue<ShaderGraphStageSettings?>(node, ShaderGraphDocument.SETTINGS_KEY, null)?.stage
                                    ?? ShaderStage.None;
                return Enum.IsDefined(stage) ? stage : ShaderStage.None;
            }
            catch (Exception exception) when (IsUnavailableLabel(exception))
            {
                return ShaderStage.None;
            }
        }
    }
}
