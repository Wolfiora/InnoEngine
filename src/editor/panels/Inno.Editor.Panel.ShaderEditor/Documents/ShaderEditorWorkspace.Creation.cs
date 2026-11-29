using System;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal ShaderNodeCreation CaptureCreation(
        Draft draft,
        string definitionID,
        Guid sourceID = default,
        string function = ""
    ) {
        ShaderGraphSnapshot snapshot = documents.Read(draft.source);
        string stage = draft.activeStage?.value ?? snapshot.document.nodes
            .FirstOrDefault(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)?.id.value ?? string.Empty;
        if (draft.createFromPort is GraphEndpoint endpoint)
        {
            stage = ShaderGraphDocument.Read(
                snapshot.document.FindNode(endpoint.nodeID)!,
                "stage",
                string.Empty,
                serialization,
                context
            );
        }
        return new ShaderNodeCreation
        {
            documentID = draft.source.documentID,
            revision = snapshot.token,
            nodeID = Guid.NewGuid().ToString("N"),
            definitionID = definitionID,
            sourceID = sourceID,
            function = function,
            stageID = stage,
            x = draft.menuPosition.x,
            y = draft.menuPosition.y,
            outputNodeID = draft.createFromPort?.nodeID.value ?? string.Empty,
            outputPortID = draft.createFromPort?.portID.value ?? string.Empty
        };
    }

    internal ShaderRerouteCreation CaptureReroute(Draft draft)
        => new()
    {
        documentID = draft.source.documentID,
        revision = documents.Read(draft.source).token,
        edgeID = draft.selectedEdge?.value ?? string.Empty,
        nodeID = Guid.NewGuid().ToString("N"),
        x = draft.menuPosition.x,
        y = draft.menuPosition.y
    };

    internal ShaderOutputCreation CaptureOutput(
        Draft draft,
        ShaderStage stage
    ) => new()
    {
        documentID = draft.source.documentID,
        revision = documents.Read(draft.source).token,
        nodeID = Guid.NewGuid().ToString("N"),
        stage = stage,
        x = draft.menuPosition.x,
        y = draft.menuPosition.y
    };

    internal bool CanCreate(
        Draft draft,
        ShaderNodeCreation creation
    ) => assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry entry)
         && interactions.For(ShaderEditorCanvas.C_AREA, entry).Query(ShaderActionIDs.C_CREATE_NODE, creation).canExecute;

    private void OnNodeCreated(EditorActionCompletedEvent completed)
    {
        if (!completed.isPresentation || completed.action is not (ShaderActionIDs.C_CREATE_NODE or ShaderActionIDs.C_CREATE_OUTPUT
                                                                  or ShaderActionIDs.C_COLLAPSE_SUBGRAPH or ShaderActionIDs.C_REROUTE)
            || completed.result.objects.Count != 1 || !completed.result.values.TryGetValue("nodeID", out string? nodeID)
        ) {
            return;
        }
        EditorObjectReference reference = completed.result.objects[0];
        if (interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            && target?.identity.persistentID == reference.persistentID
            && target is AssetFileEntry entry && TryGet(entry, out Draft draft)
        ) {
            draft.createFromPort = null;
            draft.selectedEdge = null;
            draft.selectedGroupID = string.Empty;
            draft.canvas.SelectNodes([new GraphNodeID(nodeID)]);
            if (completed.result.values.TryGetValue("stageID", out string? stageID))
            {
                draft.activeStage = new GraphNodeID(stageID);
            }
        }
    }
}
