using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Inno.Core.Collections;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaGraphCanvas
{
    private readonly Dictionary<GraphEdgeID, double> m_edgeOffsets = [];
    private readonly Dictionary<GraphEdgeID, StreamGeometry> m_edgePaths = [];
    private Dictionary<GraphNodeID, Node> m_stateNodes = [];
    private GraphNodeID? m_playingNode;
    private GraphNodeID? m_destinationNode;
    private GraphEdgeID? m_playingEdge;
    private double m_edgeProgress;

    internal bool directedEdges { get; init; }

    internal void SetPlayback(
        GraphNodeID? node,
        GraphNodeID? destination,
        GraphEdgeID? edge,
        double progress
    ) {
        progress = double.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        if (node == m_playingNode && destination == m_destinationNode && edge == m_playingEdge && progress == m_edgeProgress)
        {
            return;
        }
        m_playingNode = node;
        m_destinationNode = destination;
        m_playingEdge = edge;
        m_edgeProgress = progress;
        InvalidateCanvas();
    }

    private void PresentDirectedEdges()
    {
        m_stateNodes = m_nodes.ToDictionary(static node => node.record.id);
        m_edgeOffsets.Clear();
        foreach (var pair in m_edges.GroupBy(static edge => Pair(edge.output.nodeID, edge.input.nodeID)))
        {
            GraphEdgeRecord[] edges = pair.ToArray();
            for (int index = 0; index < edges.Length; index++)
            {
                GraphEdgeRecord edge = edges[index];
                double direction = edge.output.nodeID == pair.Key.first ? 1 : -1;
                m_edgeOffsets[edge.id] = (index - (edges.Length - 1) * 0.5) * 18 * direction;
            }
        }
    }

    private void LayoutDirectedEdges()
    {
        m_edgePaths.Clear();
        foreach (GraphEdgeRecord edge in m_edges)
        {
            if (!m_stateNodes.TryGetValue(edge.output.nodeID, out Node? from)
                || !m_stateNodes.TryGetValue(edge.input.nodeID, out Node? to)
            ) {
                continue;
            }
            Rect source = NodeBounds(from);
            Rect destination = NodeBounds(to);
            double lane = m_edgeOffsets.GetValueOrDefault(edge.id);
            if (from == to)
            {
                double height = 48 + Math.Abs(lane);
                var loopStart = new Point(source.Right - 26, source.Top);
                var loopEnd = new Point(source.Left + 26, source.Top);
                m_edgePaths[edge.id] = Curve(
                    loopStart,
                    loopStart + new Vector(0, -height),
                    loopEnd + new Vector(0, -height),
                    loopEnd
                );
                continue;
            }
            if (source.Intersects(destination))
            {
                continue;
            }

            Vector direction = Vector.Normalize(destination.Center - source.Center);
            var normal = new Vector(-direction.Y, direction.X);
            Point start = Boundary(source, direction);
            Point end = Boundary(destination, -direction);
            Vector bow = normal * lane * (4d / 3);
            Vector third = (end - start) / 3;
            m_edgePaths[edge.id] = Curve(start, start + third + bow, end - third + bow, end);
        }
    }

    private GraphEdgeID? HitDirectedEdge(Point point)
    {
        for (double width = 3; width <= 12; width += 3)
        {
            var pen = new Pen(Brushes.White, width / m_state.zoom);
            foreach (var pair in m_edgePaths)
            {
                if (pair.Value.StrokeContains(pen, point))
                {
                    return pair.Key;
                }
            }
        }
        return null;
    }

    private void DrawDirectedEdge(
        DrawingContext context,
        GraphEdgeRecord edge
    ) {
        if (!m_edgePaths.TryGetValue(edge.id, out StreamGeometry? path))
        {
            return;
        }
        bool selected = edge.id == selectedEdge;
        bool playing = edge.id == m_playingEdge;
        IBrush stroke = Brush(selected ? "EditorFocusBrush" : "EditorSecondaryTextBrush");
        context.DrawGeometry(null, new Pen(stroke, selected ? 2.5 : 1.5), path);
        double length = path.ContourLength;
        DrawArrow(context, path, length * 0.5, stroke);
        if (playing)
        {
            IBrush active = Brush("EditorGraphVectorBrush");
            double distance = length * m_edgeProgress;
            if (distance > 0 && path.TryGetSegment(0, distance, true, out Geometry? segment))
            {
                context.DrawGeometry(null, new Pen(active, 3), segment);
            }
            DrawArrow(context, path, distance, active);
        }
    }

    private void DrawStateNode(
        DrawingContext context,
        Node node,
        Rect box,
        bool selected,
        IBrush stroke
    ) {
        bool playing = node.record.id == m_playingNode;
        bool destination = node.record.id == m_destinationNode;
        IBrush active = Brush("EditorGraphVectorBrush");
        context.DrawRectangle(
            Brush(selected ? "EditorTabSelectionBrush" : playing ? "EditorModuleSelectionBrush" : "EditorRaisedBrush"),
            new Pen(playing || destination ? active : stroke, playing || selected ? 2 : 1),
            box,
            6,
            6
        );
        if (node.headerAccent is { } accent)
        {
            context.FillRectangle(accent, box.Deflate(1), 5);
        }
        if (node.isDefaultState)
        {
            context.FillRectangle(Brush("EditorConsoleWarningBrush"), new Rect(box.Left + 5, box.Top + 5, 3, box.Height - 10), 1.5f);
        }
        DrawLabel(
            context,
            node.title,
            new Point(box.Left + SOCKET_INSET, box.Center.Y),
            "EditorTextBrush",
            box.Width - 2 * SOCKET_INSET,
            TextAlignment.Center,
            centerVertically: true
        );
        foreach (Port port in node.ports)
        {
            bool hot = m_hoveredPort == port || TryGetConnection(port, out _, out _);
            Point center = m_ports[(port.endpoint, port.direction)];
            IBrush socket = hot ? active : Brush(port.brushResource);
            context.DrawEllipse(Brush("EditorPanelBrush"), new Pen(socket, hot ? 2 : 1), center, 3.5, 3.5);
        }
    }

    private static (GraphNodeID first, GraphNodeID second) Pair(
        GraphNodeID from,
        GraphNodeID to
    ) => string.CompareOrdinal(from.value, to.value) < 0 ? (from, to) : (to, from);

    private static Point Boundary(
        Rect box,
        Vector direction
    ) => box.Center + direction * Math.Min(box.Width / (2 * Math.Abs(direction.X)), box.Height / (2 * Math.Abs(direction.Y)));

    private static StreamGeometry Curve(
        Point start,
        Point first,
        Point second,
        Point end
    ) {
        var path = new StreamGeometry();
        using StreamGeometryContext builder = path.Open();
        builder.BeginFigure(start, false);
        builder.CubicBezierTo(first, second, end);
        builder.EndFigure(false);
        return path;
    }

    private static void DrawArrow(
        DrawingContext context,
        StreamGeometry path,
        double distance,
        IBrush brush
    ) {
        if (!path.TryGetPointAndTangentAtDistance(distance, out Point center, out Point tangent))
        {
            return;
        }
        var direction = new Vector(tangent.X, tangent.Y);
        var normal = new Vector(-direction.Y, direction.X);
        Point tail = center - direction * 5;
        var arrow = new StreamGeometry();
        using (StreamGeometryContext builder = arrow.Open())
        {
            builder.BeginFigure(center + direction * 6, true);
            builder.LineTo(tail + normal * 4);
            builder.LineTo(tail - normal * 4);
            builder.EndFigure(true);
        }
        context.DrawGeometry(brush, null, arrow);
    }
}
