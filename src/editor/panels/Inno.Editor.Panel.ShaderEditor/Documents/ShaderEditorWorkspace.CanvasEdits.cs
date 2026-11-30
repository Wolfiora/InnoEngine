using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal void BeginCanvasEdit(
        Draft draft,
        string name
    ) {
        CompleteCanvasEdit(draft);
        draft.canvasGesture = new EditorEditGesture(interactions, name);
        draft.editSnapshot = documents.Read(draft.source);
    }

    internal void CompleteCanvasEdit(Draft draft)
    {
        if (RetireClosedView(draft))
        {
            return;
        }
        if (draft.canvasGesture is { isActive: false })
        {
            CancelCanvasEdit(draft);
            return;
        }
        ShaderGraphSnapshot snapshot = draft.editSnapshot ?? documents.Read(draft.source);
        GraphDocument candidate = snapshot.document.Clone();
        bool changed = false;
        draft.pendingMove ??= draft.pointer.previewPositions.Count == 0
                              ? null
                              : new Dictionary<GraphNodeID, GraphPosition>(draft.pointer.previewPositions);
        if (draft.pendingMove is { } positions)
        {
            foreach ((GraphNodeID id, GraphPosition position) in positions)
            {
                GraphNodeRecord node = candidate.FindNode(id)
                                       ?? throw new InvalidOperationException("A moved Shader node no longer exists.");
                changed |= node.position != position;
                node.position = position;
            }
        }
        if (draft.resizingNode is GraphNodeID resizing && candidate.FindNode(resizing) is { } resized)
        {
            changed |= draft.resizePreviewWidth != draft.resizeStartWidth;
            resized.SetValue("editor.width", ShaderGraphDocument.Encode(draft.resizePreviewWidth, serialization, context));
        }
        if (draft.pendingLink is { } connection)
        {
            foreach (GraphEdgeRecord existing in candidate.edges.Where(edge => edge.input == connection.input).ToArray())
            {
                candidate.RemoveEdge(existing.id);
            }
            candidate.AddEdge(
                new GraphEdgeRecord(new GraphEdgeID(Guid.NewGuid().ToString("N")), connection.output, connection.input)
            );
            changed = true;
        }
        if (changed)
        {
            string name = draft.pendingLink is not null
                          ? "Connect Shader Nodes"
                          : draft.resizingNode is not null ? "Resize Shader Node" : "Move Shader Nodes";
            EditorActionRequest request = CreateEditRequest(draft, snapshot, candidate, name);
            EditorActionResult result = draft.canvasGesture is null
                                        ? interactions.Execute(request)
                                        : draft.canvasGesture.Execute(request);
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
        }
        draft.canvasGesture?.Commit();
        CancelCanvasEdit(draft);
    }

    internal static void CancelCanvasEdit(Draft draft)
    {
        draft.canvasGesture?.Dispose();
        draft.canvasGesture = null;
        draft.editSnapshot = null;
        draft.pendingLink = null;
        draft.pendingMove = null;
        draft.pointer.Cancel();
        draft.resizingNode = null;
    }

    private void CompleteCanvasEdits()
    {
        foreach (Draft draft in m_drafts.Values.ToArray())
        {
            CompleteCanvasEdit(draft);
        }
    }
}
