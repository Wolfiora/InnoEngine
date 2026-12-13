using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Editor.Interactions;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    internal EditorActionAvailability QueryReroute(
        AssetFileEntry entry,
        ShaderRerouteCreation creation
    ) {
        if (string.IsNullOrWhiteSpace(creation.nodeID)
            || !float.IsFinite(creation.x) || !float.IsFinite(creation.y)
        ) {
            return EditorActionAvailability.Unavailable("A reroute requires an explicit identity and finite position.");
        }
        var selection = new ShaderGraphSelection
        {
            documentID = creation.documentID,
            revision = creation.revision,
            edgeID = creation.edgeID
        };
        EditorActionAvailability state = QuerySelection(entry, selection, requiresNodes: false);
        if (!state.canExecute)
        {
            return state;
        }
        GraphDocument graph = Read(Open(entry)).document;
        return creation.edgeID.Length != 0 && graph.FindNode(new GraphNodeID(creation.nodeID)) is null
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("The selected edge or new node identity is unavailable.");
    }

    internal EditorActionResult CreateReroute(EditorActionContext<AssetFileEntry, ShaderRerouteCreation> action)
    {
        ShaderRerouteCreation creation = action.argument;
        ShaderDocument source = Open(action.target);
        ShaderGraphSnapshot snapshot = Read(source);
        action.cancellationToken.ThrowIfCancellationRequested();
        if (creation.documentID != source.documentID || creation.revision != snapshot.token)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The Shader graph changed after the reroute was prepared.");
        }
        GraphDocument graph = snapshot.document;
        GraphEdgeRecord edge = graph.edges.Single(value => value.id == new GraphEdgeID(creation.edgeID));
        ShaderNodePort port = Inspect(source).ports[edge.output.nodeID].Single(value => value.id == edge.output.portID.value);
        var node = new GraphNodeRecord(new GraphNodeID(creation.nodeID), "inno.shader.reroute")
        {
            position = new GraphPosition(creation.x, creation.y)
        };
        node.SetValue(
            "valueType",
            m_shaderGraphDocument.Encode(ShaderGraphType.Capture(port.type), m_serialization, context)
        );
        string stage = m_shaderGraphDocument.Read(
            graph.FindNode(edge.output.nodeID)!,
            "stage",
            string.Empty,
            m_serialization,
            context
        );
        node.SetValue("stage", m_shaderGraphDocument.Encode(stage, m_serialization, context));
        graph.AddNode(node);
        graph.RemoveEdge(edge.id);
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID(Guid.NewGuid().ToString("N")),
                edge.output,
                new GraphEndpoint(node.id, new GraphPortID("input"))
            )
        );
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID(Guid.NewGuid().ToString("N")),
                new GraphEndpoint(node.id, new GraphPortID("value")),
                edge.input
            )
        );
        var edit = new ShaderGraphEdit
        {
            assignment = CaptureAssignment(source, graph, snapshot.token),
            name = "Insert Shader Reroute"
        };
        EditorActionResult result = ApplyEdit(edit, action.operationID, action.cancellationToken);
        return result.succeeded
               ? EditorActionResult.SuccessWithValues(
                   new Dictionary<string, string> { ["nodeID"] = node.id.value },
                   EditorObjectReference.Capture(action.target)
               )
               : result;
    }
}
