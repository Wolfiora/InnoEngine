using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Opens the reusable Shader asset referenced by a graph call.
    /// </summary>
    /// <param name="node">
    /// The call from the current document snapshot.
    /// </param>
    /// <param name="source">
    /// Receives the document owned by the shared Shader document service.
    /// </param>
    /// <returns>
    /// Whether the call points to a currently available Shader asset.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryOpenSubgraph(
        GraphNodeRecord node,
        out ShaderDocument source
    ) {
        ArgumentNullException.ThrowIfNull(node);
        source = null!;
        if (node.definitionID != ShaderGraphNodes.CALL_DEFINITION_ID)
        {
            return false;
        }
        Guid assetID = ReadNodeValue(node, "sourceId", Guid.Empty);
        return assetID != Guid.Empty && m_assets.TryGetInfo(assetID, out AssetInfo? info) && info is not null
               && info.status is not (AssetImportStatus.Missing or AssetImportStatus.Conflict)
               && m_assets.TryGetFileSystemEntry(info.assetPath, out AssetFileEntry entry)
               && TryOpen(entry, out source);
    }

    internal EditorActionAvailability QueryCollapse(
        AssetFileEntry entry,
        ShaderGraphSelection selection
    ) {
        EditorActionAvailability selectionAvailability = QuerySelection(entry, selection);
        if (!selectionAvailability.canExecute)
        {
            return selectionAvailability;
        }
        GraphDocument graph = Read(Open(entry)).document;
        GraphNodeRecord[] selected = selection.nodeIDs
            .Select(id => graph.FindNode(new GraphNodeID(id)))
            .OfType<GraphNodeRecord>()
            .ToArray();
        if (selected.Length != selection.nodeIDs.Length
            || selected.Any(
                static node => (
                    node.definitionID is ShaderGraphDocument.OUTPUT_DEFINITION_ID
                    or ShaderGraphNodes.INPUT_DEFINITION_ID
                    or ShaderGraphNodes.OUTPUT_DEFINITION_ID
                )
            )
        ) {
            return EditorActionAvailability.Unavailable("Stage inputs, outputs, and function boundaries cannot be collapsed.");
        }
        string[] stages = selected
            .Select(
                node => m_shaderGraphDocument.Read(
                    node,
                    ShaderGraphDocument.STAGE_KEY,
                    string.Empty,
                    m_serialization,
                    context
                )
            )
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (stages.Length != 1 || stages[0].Length == 0)
        {
            return EditorActionAvailability.Unavailable("The selected nodes must belong to exactly one Shader stage.");
        }
        HashSet<GraphNodeID> ids = selected.Select(static node => node.id).ToHashSet();
        return graph.edges.Any(edge => ids.Contains(edge.input.nodeID) != ids.Contains(edge.output.nodeID))
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("The selection has no edges crossing its boundary.");
    }

    internal EditorActionResult CollapseSelection(
        EditorActionContext<AssetFileEntry, ShaderGraphSelection> action,
        AssetEditingModule browser
    ) {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument document, out ShaderGraphSnapshot controller);
        if (failure is not null)
        {
            return failure;
        }
        ShaderGraphInspection inspection = Inspect(document);
        GraphDocument parent = controller.document;
        HashSet<GraphNodeID> selected = action.argument.nodeIDs.Select(static id => new GraphNodeID(id)).ToHashSet();
        GraphNodeRecord[] nodes = parent.nodes.Where(node => selected.Contains(node.id)).ToArray();
        string stage = nodes
            .Select(
                node => m_shaderGraphDocument.Read(
                    node,
                    ShaderGraphDocument.STAGE_KEY,
                    string.Empty,
                    m_serialization,
                    context
                )
            )
            .Distinct(StringComparer.Ordinal)
            .Single();
        GraphEdgeRecord[] incomingEdges = parent.edges
            .Where(edge => selected.Contains(edge.input.nodeID) && !selected.Contains(edge.output.nodeID))
            .ToArray();
        GraphEdgeRecord[] outgoingEdges = parent.edges
            .Where(edge => selected.Contains(edge.output.nodeID) && !selected.Contains(edge.input.nodeID))
            .ToArray();
        IGrouping<GraphEndpoint, GraphEdgeRecord>[] inputGroups = incomingEdges.GroupBy(static edge => edge.output).ToArray();
        IGrouping<GraphEndpoint, GraphEdgeRecord>[] outputGroups = outgoingEdges.GroupBy(static edge => edge.output).ToArray();
        var inputNames = new HashSet<string>(StringComparer.Ordinal);
        var outputNames = new HashSet<string>(StringComparer.Ordinal);
        ShaderGraphNodePortDefinition[] inputs = inputGroups
            .Select(
                group => Port(
                    Unique(group.First().input.portID.value, "input", inputNames),
                    inspection.ports[group.First().input.nodeID].Single(port => port.id == group.First().input.portID.value).type,
                    required: true
                )
            )
            .ToArray();
        ShaderGraphNodePortDefinition[] outputs = outputGroups
            .Select(
                group => Port(
                    Unique(group.Key.portID.value, "output", outputNames),
                    inspection.ports[group.Key.nodeID].Single(port => port.id == group.Key.portID.value).type,
                    required: false
                )
            )
            .ToArray();
        ShaderDefinition parentDefinition = m_shaderGraphDocument.ReadDefinition(parent, m_serialization, context);
        HashSet<string> ownedBindings = nodes
            .Where(static node => node.definitionID == "inno.shader.stage-input")
            .Select(
                node => m_shaderGraphDocument.Read(
                    node,
                    ShaderGraphDocument.SETTINGS_KEY,
                    new ShaderGraphInputSettings(),
                    m_serialization,
                    context
                ).id
            )
            .ToHashSet(StringComparer.Ordinal);
        var childDefinition = new ShaderDefinition(
            "Graph Node",
            parentDefinition.properties.Where(property => ownedBindings.Contains(property.id.value)),
            [],
            []
        );
        GraphDocument child = m_shaderGraphDocument.Create(childDefinition, m_serialization, context);
        string displayName = SuggestedName(parent, selected);
        var nodeSettings = new ShaderGraphNodeSettings
        {
            displayName = displayName,
            createPath = "Project",
            kind = ShaderGraphNodeKind.Function,
            effect = outputs.Length == 0 ? ShaderGraphNodeEffect.SideEffect : ShaderGraphNodeEffect.Pure
        };
        m_shaderGraphNodes.WriteSettings(child, nodeSettings, m_serialization, context);
        float minX = nodes.Min(static node => node.position.x);
        float minY = nodes.Min(static node => node.position.y);
        var remap = new Dictionary<GraphNodeID, GraphNodeID>();
        foreach (GraphNodeRecord source in nodes)
        {
            var id = new GraphNodeID("body/" + source.id.value);
            var copy = new GraphNodeRecord(id, source.definitionID)
            {
                position = new(source.position.x - minX + 280, source.position.y - minY + 80)
            };
            foreach ((string key, GraphSerializedValue value)in source.values)
            {
                if (key != ShaderGraphDocument.STAGE_KEY)
                {
                    copy.SetValue(key, value.Clone());
                }
            }
            child.AddNode(copy);
            remap.Add(source.id, id);
        }

        foreach (GraphEdgeRecord edge in parent.edges.Where(
            edge => selected.Contains(edge.output.nodeID) && selected.Contains(edge.input.nodeID)
        )) {
            child.AddEdge(
                new GraphEdgeRecord(
                    new GraphEdgeID("body/" + edge.id.value),
                    new GraphEndpoint(remap[edge.output.nodeID], edge.output.portID),
                    new GraphEndpoint(remap[edge.input.nodeID], edge.input.portID)
                )
            );
        }
        if (inputs.Length != 0)
        {
            var boundary = new GraphNodeRecord(new GraphNodeID("function-inputs"), ShaderGraphNodes.INPUT_DEFINITION_ID)
            {
                position = new(20, 80)
            };
            boundary.SetValue(
                ShaderGraphDocument.SETTINGS_KEY,
                m_shaderGraphDocument.Encode(new ShaderGraphNodeInputSettings { ports = inputs }, m_serialization, context)
            );
            child.AddNode(boundary);
            for (int index = 0; index < inputGroups.Length; index++)
            {
                foreach (GraphEdgeRecord edge in inputGroups[index])
                {
                    child.AddEdge(
                        new GraphEdgeRecord(
                            new GraphEdgeID("input/" + edge.id.value),
                            new GraphEndpoint(boundary.id, new GraphPortID(inputs[index].id)),
                            new GraphEndpoint(remap[edge.input.nodeID], edge.input.portID)
                        )
                    );
                }
            }
        }

        if (outputs.Length != 0)
        {
            var boundary = new GraphNodeRecord(new GraphNodeID("function-outputs"), ShaderGraphNodes.OUTPUT_DEFINITION_ID)
            {
                position = new(nodes.Max(static node => node.position.x) - minX + 600, 80)
            };
            boundary.SetValue(
                ShaderGraphDocument.SETTINGS_KEY,
                m_shaderGraphDocument.Encode(
                    new ShaderGraphNodeOutputSettings { ports = outputs },
                    m_serialization,
                    context
                )
            );
            child.AddNode(boundary);
            for (int index = 0; index < outputGroups.Length; index++)
            {
                child.AddEdge(
                    new GraphEdgeRecord(
                        new GraphEdgeID("output/" + index),
                        new GraphEndpoint(remap[outputGroups[index].Key.nodeID], outputGroups[index].Key.portID),
                        new GraphEndpoint(boundary.id, new GraphPortID(outputs[index].id))
                    )
                );
            }
        }

        AssetPath path = UniquePath(document.path, displayName);
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Collapse Shader Subgraph");
        AssetFileEntry created = browser.CreateSource(path, m_graphCodec.Encode(child, m_serialization));
        Guid sourceID = AssetID(created);
        ShaderGraphNodeInterface nodeInterface = m_shaderGraphNodes.ReadInterface(child, m_serialization, context);
        GraphDocument candidate = parent.Clone();
        foreach (GraphNodeID id in selected)
        {
            candidate.RemoveNode(id);
        }
        var call = new GraphNodeRecord(new GraphNodeID(Guid.NewGuid().ToString("N")), ShaderGraphNodes.CALL_DEFINITION_ID)
        {
            position = new(nodes.Average(static node => node.position.x), nodes.Average(static node => node.position.y))
        };
        call.SetValue(ShaderGraphDocument.STAGE_KEY, m_shaderGraphDocument.Encode(stage, m_serialization, context));
        call.SetValue("sourceId", m_shaderGraphDocument.Encode(sourceID, m_serialization, context));
        call.SetValue("sourcePath", m_shaderGraphDocument.Encode(path.ToString(), m_serialization, context));
        call.SetValue(
            ShaderGraphNodes.INTERFACE_KEY,
            m_shaderGraphDocument.Encode(nodeInterface, m_serialization, context)
        );
        candidate.AddNode(call);
        for (int index = 0; index < inputGroups.Length; index++)
        {
            candidate.AddEdge(
                new GraphEdgeRecord(
                    new GraphEdgeID(Guid.NewGuid().ToString("N")),
                    inputGroups[index].Key,
                    new GraphEndpoint(call.id, new GraphPortID(inputs[index].id))
                )
            );
        }
        for (int index = 0; index < outputGroups.Length; index++)
        {
            foreach (GraphEdgeRecord edge in outputGroups[index])
            {
                candidate.AddEdge(
                    new GraphEdgeRecord(
                        new GraphEdgeID(Guid.NewGuid().ToString("N")),
                        new GraphEndpoint(call.id, new GraphPortID(outputs[index].id)),
                        edge.input
                    )
                );
            }
        }
        ShaderGraphGroup[] groups = ReadGroups(candidate).Select(group =>
        {
            group.nodes = group.nodes.Where(id => !selected.Contains(new GraphNodeID(id))).ToArray();
            return group;
        }).Where(static group => group.nodes.Length != 0).ToArray();
        candidate.SetMetadata(
            ShaderGraphGroup.METADATA_KEY,
            m_shaderGraphDocument.Encode(groups, m_serialization, context)
        );
        EditorActionResult result = CompleteSelection(
            action,
            document,
            controller,
            candidate,
            "Collapse Shader Subgraph",
            new Dictionary<string, string> { ["nodeID"] = call.id.value, ["sourceAssetID"] = sourceID.ToString("D") }
        );
        if (result.succeeded)
        {
            transaction.Commit();
        }
        return result;
    }

    private string SuggestedName(
        GraphDocument graph,
        HashSet<GraphNodeID> selected
    ) {
        ShaderGraphGroup? group = ReadGroups(graph).FirstOrDefault(value => (
            value.nodes.Length == selected.Count && value.nodes.All(id => selected.Contains(new GraphNodeID(id)))
        ));
        return group is ShaderGraphGroup exact && !string.IsNullOrWhiteSpace(exact.title) ? exact.title : "Shader Node";
    }

    private AssetPath UniquePath(
        AssetPath source,
        string name
    ) {
        AssetSourceMount mount = m_assets.sourceMounts.Single(value => value.id == source.source);
        string directory = Path.GetDirectoryName(source.localPath)?.Replace('\\', '/') ?? string.Empty;
        string safeName = string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character))
            .Trim();
        if (safeName.Length == 0)
        {
            safeName = "Shader Node";
        }
        string prefix = directory.Length == 0 ? string.Empty : directory + "/";
        var path = new AssetPath(source.source, prefix + safeName + ".ishader");
        for (int suffix = 2; File.Exists(mount.Resolve(path.localPath)) || File.Exists(mount.Resolve(path.localPath) + ".imeta"); suffix++)
        {
            path = new(source.source, prefix + safeName + " " + suffix + ".ishader");
        }
        return path;
    }

    private static ShaderGraphNodePortDefinition Port(
        string id,
        ShaderSourceType type,
        bool required
    ) => new()
    {
        id = id,
        type = ShaderGraphType.Capture(type),
        required = required
    };

    private static string Unique(
        string candidate,
        string fallback,
        HashSet<string> used
    ) {
        string root = string.IsNullOrWhiteSpace(candidate) ? fallback : candidate;
        string value = root;
        for (int suffix = 2; !used.Add(value); suffix++)
        {
            value = root + suffix;
        }
        return value;
    }
}
