using System;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal ShaderGraphSelection CaptureSelection(Draft draft)
        => new()
    {
        documentID = draft.source.documentID,
        revision = documents.Read(draft.source).token,
        nodeIDs = draft.canvas.selectedNodes.Select(static id => id.value).ToArray(),
        edgeID = draft.selectedEdge?.value ?? string.Empty,
        groupID = draft.selectedGroupID,
        stageID = draft.activeStage?.value ?? string.Empty
    };

    internal ShaderGraphPaste CapturePaste(Draft draft)
        => new()
    {
        documentID = draft.source.documentID,
        revision = documents.Read(draft.source).token,
        data = clipboard is null ? [] : (byte[])clipboard.graph.Clone(),
        sourceAssetID = clipboard?.owner ?? Guid.Empty,
        stageID = draft.activeStage?.value ?? string.Empty
    };

    private void OnGraphCommandCompleted(EditorActionCompletedEvent completed)
    {
        if (!completed.isPresentation || completed.result.objects.Count != 1
            || completed.action is not (ShaderActionIDs.C_COPY or ShaderActionIDs.C_CUT or ShaderActionIDs.C_DELETE
                                        or ShaderActionIDs.C_PASTE or ShaderActionIDs.C_DUPLICATE or ShaderActionIDs.C_GROUP
                                        or ShaderActionIDs.C_UNGROUP or ShaderActionIDs.C_FORMAT)
        ) {
            return;
        }
        EditorObjectReference reference = completed.result.objects[0];
        if (!interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            || target?.identity.persistentID != reference.persistentID
            || target is not AssetFileEntry entry || !TryGet(entry, out Draft draft)
        ) {
            return;
        }
        if (completed.result.values.TryGetValue("clipboard", out string? copied)
            && completed.result.values.TryGetValue("sourceAssetID", out string? sourceAssetID)
        ) {
            clipboard = new ShaderClipboardData(Convert.FromBase64String(copied), Guid.Parse(sourceAssetID));
        }
        if (completed.action is ShaderActionIDs.C_DELETE or ShaderActionIDs.C_CUT)
        {
            draft.selectedEdge = null;
            draft.canvas.ClearSelection();
            GraphDocument graph = documents.Read(draft.source).document;
            if (!documents.ReadGroups(graph).Any(group => group.id == draft.selectedGroupID))
            {
                draft.selectedGroupID = string.Empty;
            }
            if (draft.activeStage is GraphNodeID stage && graph.FindNode(stage) is null)
            {
                draft.activeStage = null;
            }
            draft.navigation.Cancel();
            draft.pointer.Cancel();
        }
        if (completed.action is ShaderActionIDs.C_PASTE or ShaderActionIDs.C_DUPLICATE)
        {
            draft.canvas.SelectNodes(
                completed.result.values
                    .Where(static value => value.Key.StartsWith("node/", StringComparison.Ordinal))
                    .OrderBy(static value => value.Key, StringComparer.Ordinal)
                    .Select(static value => new GraphNodeID(value.Value))
            );
        }
        if (completed.action == ShaderActionIDs.C_GROUP && completed.result.values.TryGetValue("groupID", out string? groupID))
        {
            draft.selectedGroupID = groupID;
        }
        if (completed.action == ShaderActionIDs.C_UNGROUP)
        {
            draft.selectedGroupID = string.Empty;
        }
        if (completed.action == ShaderActionIDs.C_FORMAT)
        {
            draft.frameRequested = true;
        }
    }
}

internal sealed record ShaderClipboardData(
    byte[] graph,
    Guid owner
);
