using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private readonly Stack<ParentGraph> m_graphTrail = new();

    private bool IsSubgraph(GraphNodeID id)
        => m_snapshot?.isAvailable == true && m_snapshot.document.FindNode(id)?.definitionID == ShaderGraphNodes.CALL_DEFINITION_ID;

    private bool QueueOpenSubgraph(GraphNodeID id)
    {
        if (!IsSubgraph(id))
        {
            return false;
        }
        Guid document = m_document;
        m_enqueue(() => OpenSubgraph(document, id));
        return true;
    }

    private void OpenSubgraph(
        Guid document,
        GraphNodeID id
    ) {
        if (document != m_document || m_snapshot?.document.FindNode(id) is not { } node
            || !TryResolve(document, out ShaderDocuments documents, out _, out _, out _)
        ) {
            return;
        }
        try
        {
            if (!documents.TryOpenSubgraph(node, out ShaderDocument child))
            {
                GraphStatus.status = "The subgraph asset is unavailable.";
                return;
            }
            if (child.documentID == document || m_graphTrail.Any(parent => parent.document == child.documentID))
            {
                GraphStatus.status = "The subgraph is already in this navigation path.";
                return;
            }
            m_graphTrail.Push(new ParentGraph(document, id, Canvas.viewport));
            BackToParent.IsVisible = true;
            ShowDocument(child.documentID, inspect: true);
        }
        catch (Exception exception) when ((exception is IOException or InvalidDataException or UnauthorizedAccessException
                                           or InvalidOperationException or ArgumentException or FormatException)
                                          && new RetirementFailure(exception).FindPending() is null)
        {
            GraphStatus.status = "Could not open subgraph: " + exception.Message;
        }
    }

    private void ReturnToParent()
    {
        if (!m_graphTrail.TryPop(out ParentGraph parent))
        {
            return;
        }
        BackToParent.IsVisible = m_graphTrail.Count != 0;
        ShowDocument(parent.document, inspect: false);
        Canvas.RestoreViewport(parent.viewport);
        m_newSelection = [parent.call];
    }

    private readonly record struct ParentGraph(
        Guid document,
        GraphNodeID call,
        (GraphPosition pan, float zoom) viewport
    );
}
