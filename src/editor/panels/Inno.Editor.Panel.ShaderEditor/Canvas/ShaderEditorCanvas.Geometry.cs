using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Inno.Core.Graphs;
using Inno.Editor.Graph.ImGui;
using Inno.Editor.ImGui;
using Inno.Rendering.Shaders;

using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    private void RefreshGeometry()
    {
        bool changed = draft.layoutRevision != controller.revision
                       || draft.layoutAssetRevision != owner.assets.revision || draft.layoutTypeRevision != owner.definitions.typeVersion;
        if (!changed && draft.resizingNode is GraphNodeID resizing
            && draft.layout.TryGetNode(resizing, out GraphCanvasNode? current)
            && controller.document.FindNode(resizing) is { } resizedNode
        ) {
            if (current.size.X != NodeWidth(resizedNode))
            {
                _ = draft.layout.SetNodes(draft.layout.nodes.Select(node => node.id == resizing ? DescribeNode(resizedNode) : node));
            }
            return;
        }
        if (!changed)
        {
            return;
        }
        var nodes = new List<GraphCanvasNode>(controller.document.nodes.Count);
        foreach (GraphNodeRecord node in controller.document.nodes)
        {
            nodes.Add(DescribeNode(node));
        }
        _ = draft.layout.SetNodes(nodes);
        draft.layoutRevision = controller.revision;
        draft.layoutAssetRevision = owner.assets.revision;
        draft.layoutTypeRevision = owner.definitions.typeVersion;

        GraphCanvasNode DescribeNode(GraphNodeRecord node)
        {
            float width = NodeWidth(node);
            bool split = UsesSplitPortLayout(draft.ports[node.id]);
            int left = 0;
            int right = 0;
            List<GraphCanvasPort> ports = [];
            foreach (ShaderNodePort port in draft.ports[node.id])
            {
                bool input = port.direction == GraphPortDirection.Input;
                int row = input ? left++ : right++;
                float y = C_HEADER + C_ROW * (row + 0.5f);
                var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
                ports.Add(
                    new GraphCanvasPort(
                        endpoint,
                        port.direction,
                        new Vector2(input ? 0f : width, y),
                        port.id,
                        input && !port.required,
                        draft.missingPorts.Contains(endpoint),
                        (new Vector2(split && !input ? width * 0.5f : 0f, y - C_ROW * 0.5f),
                            new Vector2(split && input ? width * 0.5f : width, y + C_ROW * 0.5f))
                    )
                );
            }
            return new GraphCanvasNode(
                node.id,
                node.position,
                new Vector2(width, C_HEADER + Rows(node) * C_ROW + 20f),
                C_HEADER,
                Title(node),
                ports
            );
        }
    }

    private bool TryPortPosition(
        GraphEndpoint endpoint,
        GraphPortDirection direction,
        out Vector2 position
    ) {
        if (draft.layout.TryGetNode(endpoint.nodeID, out GraphCanvasNode? node))
        {
            foreach (GraphCanvasPort port in node.ports)
            {
                if (port.endpoint == endpoint && port.direction == direction)
                {
                    position = view.ToScreen(draft.pointer.previewPositions.GetValueOrDefault(node.id, node.position))
                               + port.position * canvas.zoom;
                    return true;
                }
            }
        }
        position = default;
        return false;
    }

    private void Edges(EditorDrawList draw)
    {
        foreach (GraphEdgeRecord edge in controller.document.edges)
        {
            if (TryPortPosition(edge.output, GraphPortDirection.Output, out Vector2 a)
                && TryPortPosition(edge.input, GraphPortDirection.Input, out Vector2 b)
            ) {
                Curve(a, b, edge.id == draft.selectedEdge);
            }
        }
        if (canvas.pendingConnection is GraphEndpoint pending
            && canvas.pendingConnectionDirection is GraphPortDirection direction
            && TryPortPosition(pending, direction, out Vector2 start)
        ) {
            if (direction == GraphPortDirection.Output)
            {
                Curve(start, ImGuiApi.GetMousePos());
            }
            else
            {
                Curve(ImGuiApi.GetMousePos(), start);
            }
        }

        void Curve(
            Vector2 a,
            Vector2 b,
            bool selected = false
        ) => view.DrawConnection(draw, a, b, selected ? Color(0.87f, 0.72f, 1f) : Color(0.59f, 0.46f, 0.82f), selected ? 3f : 2f);
    }

    private GraphEdgeID? HitEdge(Vector2 mouse)
    {
        foreach (GraphEdgeRecord edge in controller.document.edges)
        {
            if (!TryPortPosition(edge.output, GraphPortDirection.Output, out Vector2 a)
                || !TryPortPosition(edge.input, GraphPortDirection.Input, out Vector2 b)
            ) {
                continue;
            }
            if (GraphCanvasView.HitConnection(mouse, a, b))
            {
                return edge.id;
            }
        }

        return null;
    }

    private (Vector2 min, Vector2 max) Rect(GraphNodeRecord node)
    {
        if (draft.layout.TryGetNode(node.id, out GraphCanvasNode? presentation))
        {
            return view.NodeBounds(
                presentation,
                draft.pointer.previewPositions.TryGetValue(node.id, out GraphPosition preview) ? preview : null
            );
        }
        Vector2 minimum = view.ToScreen(node.position);
        return (minimum, minimum + new Vector2(NodeWidth(node), C_HEADER + Rows(node) * C_ROW + 20f) * canvas.zoom);
    }

    private int Rows(GraphNodeRecord node)
    {
        int rows = Math.Max(
            draft.ports[node.id].Count(static port => port.direction == GraphPortDirection.Input),
            draft.ports[node.id].Count(static port => port.direction == GraphPortDirection.Output)
        );
        return rows == 0 && node.definitionID is ShaderGraphNodes.C_INPUT_DEFINITION_ID or ShaderGraphNodes.C_OUTPUT_DEFINITION_ID
               ? 1
               : rows;
    }

    private GraphNodeRecord? HitNode(Vector2 point)
        => view.HitNode(draft.layout, point) is { } node ? controller.document.FindNode(node.id) : null;

    private PortHandle? HitPort(Vector2 point)
        => view.HitPort(draft.layout, point) is { } port ? new PortHandle(port.endpoint, port.direction) : null;

    private GraphNodeRecord? HitResizeHandle(Vector2 point)
    {
        foreach (GraphNodeRecord node in controller.document.nodes.Reverse())
        {
            (Vector2 min, Vector2 max) rect = Rect(node);
            if (ContainsResizeHandle(rect, point))
            {
                return node;
            }
        }

        return null;
    }

    private bool ContainsResizeHandle(
        (Vector2 min, Vector2 max) rect,
        Vector2 point
    ) {
        float extent = MathF.Max(10f, C_RESIZE_HANDLE * canvas.zoom);
        return point.X >= rect.max.X - extent && point.X <= rect.max.X + 2f && point.Y >= rect.max.Y - extent && point.Y <= rect.max.Y + 2f;
    }

    private float NodeWidth(
        GraphNodeRecord node,
        bool includePreview = true
    ) {
        if (includePreview && draft.resizingNode == node.id)
        {
            return draft.resizePreviewWidth;
        }
        float width = Read(node, C_NODE_WIDTH, C_DEFAULT_WIDTH);
        return float.IsFinite(width) ? Math.Clamp(width, C_MINIMUM_WIDTH, C_MAXIMUM_WIDTH) : C_DEFAULT_WIDTH;
    }

    private ShaderNodePort Port(PortHandle handle)
        => draft.ports[handle.endpoint.nodeID].Single(
            port => port.id == handle.endpoint.portID.value && port.direction == handle.direction
        );

    private ShaderNodePort Port(GraphEndpoint endpoint) => draft.ports[endpoint.nodeID].Single(port => port.id == endpoint.portID.value);

    private GraphPosition ToGraph(Vector2 point) => view.ToGraph(point);
}
