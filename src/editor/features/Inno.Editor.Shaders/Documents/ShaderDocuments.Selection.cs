using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Decodes caller-owned visual groups from a detached graph on the workspace owner thread.
    /// </summary>
    /// <param name="graph">
    /// Detached graph to inspect; reading does not mutate the graph or record History.
    /// </param>
    /// <returns>
    /// Independent groups and node identifier arrays, without presentation or plugin references.
    /// </returns>
    public ShaderGraphGroup[] ReadGroups(GraphDocument graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.metadata.TryGetValue(ShaderGraphGroup.C_METADATA_KEY, out GraphSerializedValue? value)
               ? ShaderGraphDocument.Decode<ShaderGraphGroup[]>(value, m_serialization, context)
               : [];
    }

    internal EditorActionState QuerySelection(
        AssetFileEntry entry,
        ShaderGraphSelection selection,
        bool requiresNodes = true,
        bool writes = true,
        bool allowsOutputs = true
    ) {
        if (!TryGet(entry, out ShaderDocument source) || writes && source.readOnly)
        {
            return new EditorActionState(true, false, unavailableReason: "The Shader source is not open or is read-only.");
        }
        GraphDocument graph = Read(source).document;
        string? invalid = ValidateSelection(graph, selection, requiresNodes);
        if (invalid is not null)
        {
            return new EditorActionState(true, false, unavailableReason: invalid);
        }
        if (!allowsOutputs && selection.nodeIDs.Any(id => (
            graph.FindNode(new GraphNodeID(id))!.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID
        ))) {
            return new EditorActionState(true, false, unavailableReason: "A Shader stage output cannot be duplicated.");
        }
        return EditorActionState.enabled;
    }

    internal EditorActionResult RemoveSelection(
        EditorActionContext<AssetFileEntry, ShaderGraphSelection> action,
        bool copy
    ) {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        if (action.argument.nodeIDs.Length == 0 && action.argument.edgeID.Length == 0)
        {
            return EditorActionResult.Success(EditorObjectReference.Capture(action.target));
        }
        GraphNodeID[] nodes = action.argument.nodeIDs.Select(static id => new GraphNodeID(id)).ToArray();
        IReadOnlyDictionary<string, string>? values = copy ? CopyValues(source, snapshot.document, nodes) : null;
        GraphDocument graph = ShaderGraphBindings.RemoveNodes(snapshot.document, nodes, m_serialization, context);
        if (action.argument.edgeID.Length != 0)
        {
            graph.RemoveEdge(new GraphEdgeID(action.argument.edgeID));
        }
        ShaderGraphGroup[] groups = ReadGroups(graph).Select(group =>
        {
            group.nodes = group.nodes.Where(id => graph.FindNode(new GraphNodeID(id)) is not null).ToArray();
            return group;
        }).Where(static group => group.nodes.Length != 0).ToArray();
        graph.SetMetadata(ShaderGraphGroup.C_METADATA_KEY, ShaderGraphDocument.Encode(groups, m_serialization, context));
        return CompleteSelection(action, source, snapshot, graph, copy ? "Cut Shader Nodes" : "Delete Shader Nodes", values);
    }

    internal EditorActionResult CopySelection(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        GraphNodeID[] nodes = action.argument.nodeIDs.Select(static id => new GraphNodeID(id)).ToArray();
        return EditorActionResult.SuccessWithValues(
            CopyValues(source, snapshot.document, nodes),
            EditorObjectReference.Capture(action.target)
        );
    }

    internal EditorActionResult DisconnectSelection(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        GraphDocument graph = snapshot.document;
        var ids = new HashSet<string>(action.argument.nodeIDs, StringComparer.Ordinal);
        GraphEdgeRecord[] edges = graph.edges.Where(edge => (
            ids.Contains(edge.input.nodeID.value) || ids.Contains(edge.output.nodeID.value)
        )).ToArray();
        foreach (GraphEdgeRecord edge in edges)
        {
            graph.RemoveEdge(edge.id);
        }
        return CompleteSelection(action, source, snapshot, graph, "Disconnect Shader Nodes");
    }

    internal EditorActionResult GroupSelection(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        GraphDocument graph = snapshot.document;
        ShaderGraphGroup[] groups = ReadGroups(graph);
        var group = new ShaderGraphGroup
        {
            id = Guid.NewGuid().ToString("N"),
            title = "Group " + (groups.Length + 1),
            nodes = (string[])action.argument.nodeIDs.Clone()
        };
        groups = [..groups, group];
        graph.SetMetadata(ShaderGraphGroup.C_METADATA_KEY, ShaderGraphDocument.Encode(groups, m_serialization, context));
        return CompleteSelection(
            action,
            source,
            snapshot,
            graph,
            "Group Shader Nodes",
            new Dictionary<string, string> { ["groupID"] = group.id }
        );
    }

    internal EditorActionResult UngroupSelection(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        GraphDocument graph = snapshot.document;
        var selected = new HashSet<string>(action.argument.nodeIDs, StringComparer.Ordinal);
        ShaderGraphGroup[] groups = ReadGroups(graph).Where(group => (
            action.argument.groupID.Length != 0
            ? group.id != action.argument.groupID
            : !group.nodes.All(selected.Contains)
        )).ToArray();
        graph.SetMetadata(ShaderGraphGroup.C_METADATA_KEY, ShaderGraphDocument.Encode(groups, m_serialization, context));
        return CompleteSelection(action, source, snapshot, graph, "Ungroup Shader Nodes");
    }

    internal EditorActionResult FormatGraph(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        return failure ?? CompleteSelection(
            action,
            source,
            snapshot,
            ShaderGraphAutoLayout.Apply(snapshot.document, m_serialization, context, m_definitions.Describe),
            "Format Shader Graph"
        );
    }

    internal EditorActionResult? PrepareSelection(
        EditorActionContext<AssetFileEntry, ShaderGraphSelection> action,
        out ShaderDocument source,
        out ShaderGraphSnapshot snapshot
    ) {
        source = Open(action.target);
        snapshot = Read(source);
        action.cancellationToken.ThrowIfCancellationRequested();
        if (source.documentID != action.argument.documentID || snapshot.token != action.argument.revision)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Conflict,
                "The Shader selection was captured before the document changed."
            );
        }
        string? invalid = ValidateSelection(snapshot.document, action.argument, requiresNodes: false);
        return invalid is null ? null : EditorActionResult.Failure(EditorActionStatus.InvalidArguments, invalid);
    }

    internal EditorActionResult CompleteSelection(
        EditorActionContext<AssetFileEntry, ShaderGraphSelection> action,
        ShaderDocument source,
        ShaderGraphSnapshot snapshot,
        GraphDocument graph,
        string name,
        IReadOnlyDictionary<string, string>? values = null
    ) {
        var edit = new ShaderGraphEdit { assignment = CaptureAssignment(source, graph, snapshot.token), name = name };
        EditorActionResult result = ApplyEdit(edit, action.operationID, action.cancellationToken);
        if (!result.succeeded)
        {
            return result;
        }
        return values is null
               ? EditorActionResult.Success(EditorObjectReference.Capture(action.target))
               : EditorActionResult.SuccessWithValues(values, EditorObjectReference.Capture(action.target));
    }

    private IReadOnlyDictionary<string, string> CopyValues(
        ShaderDocument source,
        GraphDocument graph,
        GraphNodeID[] nodes
    ) => new Dictionary<string, string>
    {
        ["clipboard"] = Convert.ToBase64String(
            GraphDocumentCodec.Encode(ShaderGraphClipboard.Copy(graph, nodes, m_serialization, context), m_serialization)
        ),
        ["sourceAssetID"] = source.id.ToString("D")
    };

    private static string? ValidateSelection(
        GraphDocument graph,
        ShaderGraphSelection selection,
        bool requiresNodes
    ) {
        if (selection.nodeIDs is null || selection.edgeID is null || selection.groupID is null || selection.stageID is null
            || requiresNodes && selection.nodeIDs.Length == 0
            || selection.nodeIDs.Any(string.IsNullOrWhiteSpace)
            || selection.nodeIDs.Distinct(StringComparer.Ordinal).Count() != selection.nodeIDs.Length
        ) {
            return "The Shader action requires distinct, nonempty node identities.";
        }
        if (selection.nodeIDs.Any(id => graph.FindNode(new GraphNodeID(id)) is null))
        {
            return "A selected Shader node no longer exists.";
        }
        if (selection.edgeID.Length != 0 && !graph.edges.Any(edge => edge.id.value == selection.edgeID))
        {
            return "The selected Shader edge no longer exists.";
        }
        if (selection.stageID.Length != 0
            && graph.FindNode(new GraphNodeID(selection.stageID))?.definitionID != ShaderGraphDocument.C_OUTPUT_DEFINITION_ID
        ) {
            return "The explicitly selected Shader stage is unavailable.";
        }
        return null;
    }
}
