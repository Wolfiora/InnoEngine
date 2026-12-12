using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Core.Collections;
using Inno.Editor.Graph;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaGraphCanvas : Panel
{
    private const double NODE_WIDTH = 204;
    private const double HEADER_HEIGHT = 30;
    private const double PORT_HEIGHT = 23;
    internal const double COMPACT_PORT_HEIGHT = 14;
    private const double NODE_GAP = 24;
    private const double SOCKET_INSET = 12;
    private const int GRID_SPACING = 24;
    private readonly GraphCanvasState m_state = new();
    private readonly Dictionary<GraphNodeID, GraphPosition> m_preview = [];
    private Node[] m_nodes = [];
    private Group[] m_groups = [];
    private IReadOnlyList<GraphEdgeRecord> m_edges = [];
    private IReadOnlyDictionary<GraphEdgeID, float>? m_edgeWeights;
    private IReadOnlySet<GraphNodeID>? m_hiddenNodes;
    private Dictionary<(GraphEndpoint endpoint, GraphPortDirection direction), Point> m_ports = [];
    private Point m_press;
    private Point m_pointer;
    private bool m_panning;
    private bool m_moving;
    private bool m_movePending;
    private bool m_selectingRegion;
    private bool m_extendRegionSelection;
    private bool m_framed;
    private Port? m_hoveredPort;
    private GraphEdgeRecord? m_reconnecting;

    /// <summary>
    /// Initializes the focusable canvas for XAML.
    /// </summary>
    public AvaloniaGraphCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        InitializeLayers();
        ActualThemeVariantChanged += (
            _,
            _
        ) => UpdateLayoutAndDrawing();
    }

    internal bool canEdit { get; set; }
    internal IReadOnlyCollection<GraphNodeID> selectedNodes => m_state.selectedNodes;
    internal GraphEdgeID? selectedEdge { get; private set; }
    internal (GraphPosition pan, float zoom) viewport => (m_state.pan, m_state.zoom);
    internal Func<GraphEndpoint, GraphEndpoint, bool>? canConnectPorts { get; set; }
    internal Func<GraphNodeID, bool>? openNode { get; set; }
    internal Func<IReadOnlyDictionary<GraphNodeID, GraphPosition>, bool>? moveNodes { get; set; }

    internal event Action? selectionChanged;
    internal event Action<GraphEndpoint, GraphEndpoint, GraphEdgeID?>? portsConnected;
    internal event Action<GraphEdgeID>? portDisconnected;

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!m_framed && m_nodes.Length != 0)
        {
            Frame(finalSize);
        }
        return base.ArrangeOverride(finalSize);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint pointer = e.GetCurrentPoint(this);
        Point position = pointer.Position;
        if (pointer.Properties.IsMiddleButtonPressed)
        {
            m_panning = true;
        }
        else if (pointer.Properties.IsLeftButtonPressed)
        {
            if (m_movePending || !IsCanvasSurface(e.Source))
            {
                return;
            }
            GraphPosition graph = ToGraph(position);
            Port? port = HitPort(graph);
            if (canEdit && port is not null)
            {
                BeginConnection(port);
            }
            else
            {
                if (e.ClickCount == 2 && e.KeyModifiers == KeyModifiers.None
                    && HitNode(graph) is { } hit && openNode?.Invoke(hit.record.id) == true
                ) {
                    e.Handled = true;
                    return;
                }
                SelectAt(graph, e.KeyModifiers);
            }
        }
        else
        {
            return;
        }
        m_press = position;
        m_pointer = position;
        HoverPort(null);
        Focus();
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateCanvas();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point position = e.GetPosition(this);
        SetMinimapHover(e.Pointer.Captured != this && MinimapBounds().Contains(position));
        if (e.Pointer.Captured != this)
        {
            HoverPort(m_minimapHovered || !IsCanvasSurface(e.Source) ? null : HitPort(ToGraph(position)));
            return;
        }
        if (m_panning)
        {
            Vector delta = position - m_pointer;
            m_state.PanBy((float)delta.X, (float)delta.Y);
        }
        if (m_moving)
        {
            PreviewMove(position);
        }
        m_pointer = position;
        UpdateLayoutAndDrawing();
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetMinimapHover(false);
        HoverPort(null);
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Captured != this)
        {
            return;
        }
        Point end = e.GetPosition(this);
        CompleteConnection(end);
        Vector movement = end - m_press;
        if (m_selectingRegion)
        {
            SelectRegion(end, movement.Length >= 4);
        }
        if (m_moving && movement.Length >= 3)
        {
            PreviewMove(end);
            m_movePending = moveNodes?.Invoke(new Dictionary<GraphNodeID, GraphPosition>(m_preview)) == true;
        }
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelGesture();
        UpdateLayoutAndDrawing();
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Point pivot = e.GetPosition(this);
        m_state.ZoomAt((float)Math.Pow(1.14, e.Delta.Y), (float)pivot.X, (float)pivot.Y);
        e.Handled = true;
        UpdateLayoutAndDrawing();
    }

    internal void Present(
        Node[] nodes,
        IReadOnlyList<GraphEdgeRecord> edges,
        Group[] groups,
        IReadOnlySet<GraphNodeID>? hiddenNodes = null
    ) {
        m_movePending = false;
        CancelGesture();
        Node[] previousNodes = m_nodes;
        m_nodes = nodes.Select(static node => node with
        {
            ports = node.ports.OrderBy(static port => port.direction == GraphPortDirection.Input).ToArray()
        }).ToArray();
        m_edges = edges;
        if (directedEdges)
        {
            PresentDirectedEdges();
        }
        m_groups = groups;
        m_hiddenNodes = hiddenNodes;
        PresentFields(previousNodes);
        if (selectedEdge is { } edge && !edges.Any(candidate => candidate.id == edge))
        {
            selectedEdge = null;
        }
        m_state.SelectNodes(selectedNodes.Where(id => nodes.Any(node => node.record.id == id)).ToArray());
        if (!m_framed && nodes.Length > 0 && Bounds.Width > 0)
        {
            FrameAll();
        }
        UpdateLayoutAndDrawing();
    }

    internal void RejectMove()
    {
        m_movePending = false;
        m_preview.Clear();
        UpdateLayoutAndDrawing();
    }

    internal void SetEdgeWeights(IReadOnlyDictionary<GraphEdgeID, float>? weights)
    {
        m_edgeWeights = weights;
        InvalidateCanvas();
    }

    internal void SelectNodes(IEnumerable<GraphNodeID> nodes)
    {
        selectedEdge = null;
        m_state.SelectNodes(nodes);
        UpdateLayoutAndDrawing();
    }

    internal void SelectAll()
    {
        SelectNodes(m_nodes.Select(static node => node.record.id));
        selectionChanged?.Invoke();
    }

    internal void SelectEdge(GraphEdgeID edge)
    {
        m_state.ClearSelection();
        selectedEdge = edge;
        UpdateLayoutAndDrawing();
    }

    internal GraphPosition FindInsertionPosition()
    {
        GraphPosition center = ToGraph(new Point(Bounds.Width / 2, Bounds.Height / 2));
        double x = center.x - NODE_WIDTH / 2;
        double y = center.y;
        foreach (Node node in m_nodes)
        {
            Rect box = NodeBounds(node);
            if (box.Right + NODE_GAP > x && box.Left - NODE_GAP < x + NODE_WIDTH)
            {
                y = Math.Max(y, box.Bottom + NODE_GAP);
            }
        }
        return new GraphPosition((float)x, (float)y);
    }

    internal void RevealNode(GraphNodeID id)
    {
        Node? node = Array.Find(m_nodes, candidate => candidate.record.id == id);
        if (node is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }
        Rect box = NodeBounds(node);
        GraphPosition topLeft = ToGraph(default);
        GraphPosition bottomRight = ToGraph(new Point(Bounds.Width, Bounds.Height));
        if (box.Left < topLeft.x || box.Top < topLeft.y || box.Right > bottomRight.x || box.Bottom > bottomRight.y)
        {
            m_state.SetViewport(
                new GraphPosition(
                    (float)(Bounds.Width / 2 - box.Center.X * m_state.zoom),
                    (float)(Bounds.Height / 2 - box.Center.Y * m_state.zoom)
                ),
                m_state.zoom
            );
            UpdateLayoutAndDrawing();
        }
    }

    internal void FrameAll() => Frame(Bounds.Size);

    internal void RestoreViewport((GraphPosition pan, float zoom) viewport)
    {
        m_state.SetViewport(viewport.pan, viewport.zoom);
        m_framed = true;
        UpdateLayoutAndDrawing();
    }

    internal void ResetView()
    {
        m_framed = false;
        m_state.ClearSelection();
        m_state.SetViewport(new GraphPosition(32, 32), 1);
        selectedEdge = null;
        m_collapsedNodes.Clear();
        Present([], [], []);
    }

    internal GraphPosition ToGraph(Point point)
        => new((float)((point.X - m_state.pan.x) / m_state.zoom), (float)((point.Y - m_state.pan.y) / m_state.zoom));

    internal GraphNodeID? FindNode(GraphPosition position) => HitNode(position)?.record.id;

    internal GraphEdgeID? FindEdge(GraphPosition position) => HitEdge(new Point(position.x, position.y));

    internal static IBrush NodeAccent(
        string key,
        uint? color = null
    ) => new ImmutableSolidColorBrush(NodeColor(key, color), 0.31);

    internal static Color NodeColor(
        string key,
        uint? color
    ) {
        if (color is { } packed)
        {
            return Color.FromUInt32(packed);
        }
        // The default hue stays stable when the workspace or process is reopened.
        uint hash = 2_166_136_261;
        foreach (char character in key)
        {
            hash = unchecked((hash ^ character) * 16_777_619);
        }
        return new HslColor(1, hash % 360, 0.64, 0.50).ToRgb();
    }

    private void DrawCanvas(DrawingContext context)
    {
        context.FillRectangle(Brush("EditorCanvasBrush"), new Rect(Bounds.Size));
        DrawGrid(context);
        DrawGraph(context);
        Vector movement = m_pointer - m_press;
        if (m_selectingRegion && movement.Length >= 4)
        {
            context.DrawRectangle(Brush("EditorHoverBrush"), new Pen(Brush("EditorFocusBrush")), new Rect(m_press, m_pointer).Normalize());
        }
    }

    private void BeginConnection(Port port)
    {
        if (!directedEdges && port.direction == GraphPortDirection.Input)
        {
            m_reconnecting = m_edges.FirstOrDefault(edge => edge.input == port.endpoint);
        }
        if (m_reconnecting is { } edge)
        {
            m_state.BeginConnection(edge.output, GraphPortDirection.Output);
        }
        else
        {
            m_state.BeginConnection(port.endpoint, port.direction);
        }
    }

    private void CompleteConnection(Point end)
    {
        Vector movement = end - m_press;
        if (m_state.pendingConnection is null || movement.Length < 4)
        {
            return;
        }
        GraphPosition position = ToGraph(end);
        Port? second = HitPort(position);
        if (second is not null && TryGetConnection(second, out GraphEndpoint output, out GraphEndpoint input))
        {
            if (m_reconnecting?.input != input || m_reconnecting?.output != output)
            {
                portsConnected?.Invoke(output, input, m_reconnecting?.id);
            }
        }
        else if (second is null && m_reconnecting is { } edge && new Rect(Bounds.Size).Contains(end)
                 && !m_nodes.Any(node => NodeBounds(node).Contains(new Point(position.x, position.y)))
        ) {
            portDisconnected?.Invoke(edge.id);
        }
    }

    private void DrawGraph(DrawingContext context)
    {
        using DrawingContext.PushedState transform = context.PushTransform(
            Matrix.CreateScale(m_state.zoom, m_state.zoom) * Matrix.CreateTranslation(m_state.pan.x, m_state.pan.y)
        );
        DrawGroups(context);
        foreach (GraphEdgeRecord edge in m_edges)
        {
            if (edge.id == m_reconnecting?.id)
            {
                continue;
            }
            if (directedEdges)
            {
                DrawDirectedEdge(context, edge);
                continue;
            }
            bool hasOutput = m_ports.TryGetValue((edge.output, GraphPortDirection.Output), out Point output);
            bool hasInput = m_ports.TryGetValue((edge.input, GraphPortDirection.Input), out Point input);
            if (hasOutput && hasInput)
            {
                float weight = m_edgeWeights?.GetValueOrDefault(edge.id) ?? 0f;
                bool highlight = weight > 0 || edge.id == selectedEdge;
                DrawEdge(
                    context,
                    output,
                    input,
                    Brush(highlight ? "EditorFocusBrush" : "EditorSecondaryTextBrush"),
                    2 + 2 * weight
                );
            }
            else if (hasOutput && m_hiddenNodes?.Contains(edge.input.nodeID) == true)
            {
                DrawBoundary(context, output, 24);
            }
            else if (hasInput && m_hiddenNodes?.Contains(edge.output.nodeID) == true)
            {
                DrawBoundary(context, input, -24);
            }
        }
        if (m_state.pendingConnection is { } source && m_state.pendingConnectionDirection is { } direction
            && m_ports.TryGetValue((source, direction), out Point endpoint)
        ) {
            GraphPosition pointer = ToGraph(m_pointer);
            Port? target = HitPort(pointer);
            bool compatible = target is not null && TryGetConnection(target, out _, out _);
            Point cursor = compatible ? m_ports[(target!.endpoint, target.direction)] : new Point(pointer.x, pointer.y);
            if (compatible && target!.direction == GraphPortDirection.Output && m_reconnecting is { } reconnecting
                && m_ports.TryGetValue((reconnecting.input, GraphPortDirection.Input), out Point input)
            ) {
                DrawEdge(context, cursor, input, Brush("EditorFocusBrush"));
            }
            else if (direction == GraphPortDirection.Input)
            {
                DrawEdge(context, cursor, endpoint, Brush("EditorFocusBrush"));
            }
            else
            {
                DrawEdge(context, endpoint, cursor, Brush("EditorFocusBrush"));
            }
        }
    }

    private void Frame(Size viewport)
    {
        if (m_nodes.Length == 0 || viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }
        Rect graph = GraphBounds();
        float zoom = (float)Math.Clamp(Math.Min((viewport.Width - 64) / graph.Width, (viewport.Height - 64) / graph.Height), 0.1, 1);
        m_state.SetViewport(
            new GraphPosition(
                (float)(viewport.Width / 2 - graph.Center.X * zoom),
                (float)(viewport.Height / 2 - graph.Center.Y * zoom)
            ),
            zoom
        );
        m_framed = true;
        UpdateLayoutAndDrawing();
    }

    private void SelectAt(
        GraphPosition position,
        KeyModifiers modifiers
    ) {
        var point = new Point(position.x, position.y);
        Node? hit = HitNode(position);
        bool extend = (modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0;
        selectedEdge = null;
        if (hit is null)
        {
            selectedEdge = HitEdge(point);
            if (selectedEdge is null)
            {
                m_selectingRegion = true;
                m_extendRegionSelection = extend;
                return;
            }
            m_state.ClearSelection();
        }
        else if (extend)
        {
            m_state.ToggleNode(hit.record.id);
        }
        else
        {
            if (!selectedNodes.Contains(hit.record.id))
            {
                m_state.SelectNodes([hit.record.id]);
            }
            m_moving = canEdit;
        }
        selectionChanged?.Invoke();
    }

    private Node? HitNode(GraphPosition position)
        => m_nodes.LastOrDefault(node => NodeBounds(node).Contains(new Point(position.x, position.y)));

    private void SelectRegion(
        Point end,
        bool dragged
    ) {
        IEnumerable<GraphNodeID> picked = [];
        if (dragged)
        {
            GraphPosition start = ToGraph(m_press);
            GraphPosition finish = ToGraph(end);
            Rect region = new Rect(new Point(start.x, start.y), new Point(finish.x, finish.y)).Normalize();
            picked = m_nodes.Where(node => region.Intersects(NodeBounds(node))).Select(static node => node.record.id);
        }
        m_state.SelectNodes(m_extendRegionSelection ? selectedNodes.Concat(picked).ToArray() : picked);
        selectionChanged?.Invoke();
    }

    private void CancelGesture()
    {
        m_panning = false;
        m_moving = false;
        m_selectingRegion = false;
        if (!m_movePending)
        {
            m_preview.Clear();
        }
        m_reconnecting = null;
        m_state.CancelConnection();
    }

    private void PreviewMove(Point position)
    {
        Vector offset = (position - m_press) / m_state.zoom;
        foreach (Node node in m_nodes.Where(node => selectedNodes.Contains(node.record.id)))
        {
            GraphPosition origin = node.record.position;
            m_preview[node.record.id] = new GraphPosition(origin.x + (float)offset.X, origin.y + (float)offset.Y);
        }
    }

    private Rect NodeBounds(Node node)
    {
        GraphPosition point = m_preview.GetValueOrDefault(node.record.id, node.record.position);
        if (directedEdges)
        {
            return new Rect(point.x, point.y, NODE_WIDTH, HEADER_HEIGHT);
        }
        double body = m_collapsedNodes.Contains(node.record.id)
                      ? Math.Max(
                          node.ports.Count(static port => port.direction == GraphPortDirection.Input),
                          node.ports.Count(static port => port.direction == GraphPortDirection.Output)
                      ) * SOCKET_HEIGHT
                      : node.ports.Length * NodePortHeight(node) + FieldHeight(node);
        return new Rect(point.x, point.y, NODE_WIDTH, NodeHeaderHeight(node) + Math.Max(NodePortHeight(node), body));
    }

    private Dictionary<(GraphEndpoint endpoint, GraphPortDirection direction), Point> PortPositions()
    {
        var positions = new Dictionary<(GraphEndpoint endpoint, GraphPortDirection direction), Point>();
        foreach (Node node in m_nodes)
        {
            Rect box = NodeBounds(node);
            bool collapsed = m_collapsedNodes.Contains(node.record.id);
            int inputs = 0;
            int outputs = 0;
            for (int index = 0; index < node.ports.Length; index++)
            {
                Port port = node.ports[index];
                bool input = port.direction == GraphPortDirection.Input;
                double x = input ? box.Left : box.Right;
                if (directedEdges)
                {
                    positions[(port.endpoint, port.direction)] = new Point(x, box.Center.Y);
                    continue;
                }
                double offset = collapsed
                                ? ((input ? inputs++ : outputs++) + 0.5) * SOCKET_HEIGHT
                                : (index + 0.5) * NodePortHeight(node) + (input ? FieldHeight(node) : 0);
                positions[(port.endpoint, port.direction)] = new Point(x, box.Top + NodeHeaderHeight(node) + offset);
            }
        }
        return positions;
    }

    private Port? HitPort(GraphPosition position)
    {
        for (int index = m_nodes.Length - 1; index >= 0; index--)
        {
            Port? hit = null;
            double limit = Math.Clamp(8 / m_state.zoom, 6, SOCKET_INSET);
            foreach (Port port in m_nodes[index].ports)
            {
                Point center = m_ports[(port.endpoint, port.direction)];
                double distance = new Vector(center.X - position.x, center.Y - position.y).Length;
                if (distance < limit)
                {
                    hit = port;
                    limit = distance;
                }
            }
            if (hit is not null || NodeBounds(m_nodes[index]).Contains(new Point(position.x, position.y)))
            {
                return hit;
            }
        }
        return null;
    }

    private bool TryGetConnection(
        Port target,
        out GraphEndpoint output,
        out GraphEndpoint input
    ) {
        output = default;
        input = default;
        if (m_state.pendingConnection is not { } source)
        {
            return false;
        }
        if (target.direction == GraphPortDirection.Input && m_state.pendingConnectionDirection == GraphPortDirection.Output)
        {
            output = source;
            input = target.endpoint;
        }
        else if (target.direction == GraphPortDirection.Output
                 && (m_reconnecting is not null || m_state.pendingConnectionDirection == GraphPortDirection.Input)
        ) {
            output = target.endpoint;
            input = m_reconnecting?.input ?? source;
        }
        else
        {
            return false;
        }
        return output.nodeID != input.nodeID && canConnectPorts?.Invoke(output, input) != false;
    }

    private void DrawBoundary(
        DrawingContext context,
        Point socket,
        double offset
    ) => context.DrawLine(new Pen(Brush("EditorSecondaryTextBrush"), 1.5, DashStyle.Dash), socket, socket + new Vector(offset, 0));

    private void HoverPort(Port? port)
    {
        if (m_hoveredPort == port)
        {
            return;
        }
        m_hoveredPort = port;
        string? tip = port is null ? null : $"{port.label} · {port.typeLabel}";
        if (port is not null && port.label != port.endpoint.portID.value)
        {
            tip += $"\n{port.endpoint.portID.value}";
        }
        if (port is not null && m_hiddenNodes is { } hidden && m_edges.Any(edge => (
            (edge.input == port.endpoint && hidden.Contains(edge.output.nodeID))
            || (edge.output == port.endpoint && hidden.Contains(edge.input.nodeID))
        ))) {
            tip += " · Linked outside this view";
        }
        ToolTip.SetTip(this, tip);
        InvalidateCanvas();
    }

    private GraphEdgeID? HitEdge(Point point)
    {
        if (directedEdges)
        {
            return HitDirectedEdge(point);
        }
        foreach (GraphEdgeRecord edge in m_edges)
        {
            if (m_ports.TryGetValue((edge.output, GraphPortDirection.Output), out Point output)
                && m_ports.TryGetValue((edge.input, GraphPortDirection.Input), out Point input)
                && EdgeGeometry(output, input).StrokeContains(new Pen(Brushes.White, 12 / m_state.zoom), point)
            ) {
                return edge.id;
            }
        }
        return null;
    }

    private IBrush Brush(string key)
        => this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : Brushes.Transparent;

    private void DrawGrid(DrawingContext context)
    {
        double spacing = GRID_SPACING * m_state.zoom;
        if (spacing < 9)
        {
            spacing *= 4;
        }
        var pen = new Pen(Brush("EditorCanvasGridBrush"));
        for (double x = m_state.pan.x % spacing; x < Bounds.Width; x += spacing)
        {
            context.DrawLine(pen, new Point(x, 0), new Point(x, Bounds.Height));
        }
        for (double y = m_state.pan.y % spacing; y < Bounds.Height; y += spacing)
        {
            context.DrawLine(pen, new Point(0, y), new Point(Bounds.Width, y));
        }
    }

    private void DrawNode(
        DrawingContext context,
        Node node
    ) {
        Rect box = NodeBounds(node);
        double titleInset = node.compact ? SOCKET_INSET : DISCLOSURE_SIZE + 8;
        bool selected = selectedNodes.Contains(node.record.id);
        IBrush stroke = Brush(selected ? "EditorFocusBrush" : "EditorControlBorderBrush");
        if (directedEdges)
        {
            DrawStateNode(context, node, box, selected, stroke);
            return;
        }
        double headerHeight = NodeHeaderHeight(node);
        context.DrawRectangle(Brush("EditorRaisedBrush"), new Pen(stroke, selected ? 2 : 1), box, 6, 6);
        if (!node.compact)
        {
            using (context.PushClip(new Rect(box.Left + 1, box.Top + 1, box.Width - 2, headerHeight - 1)))
            {
                context.FillRectangle(Brush(selected ? "EditorTabSelectionBrush" : "EditorInspectorSectionBrush"), box.Deflate(1), 5);
                if (node.headerAccent is { } accent)
                {
                    context.FillRectangle(accent, box.Deflate(1), 5);
                }
            }
            context.DrawLine(new Pen(stroke), new Point(box.Left, box.Top + headerHeight), new Point(box.Right, box.Top + headerHeight));
        }
        DrawLabel(
            context,
            node.title,
            new Point(box.Left + titleInset, box.Top + headerHeight / 2),
            "EditorTextBrush",
            box.Width - 2 * titleInset,
            TextAlignment.Center,
            centerVertically: true
        );
        bool collapsed = m_collapsedNodes.Contains(node.record.id);
        foreach (Port port in node.ports)
        {
            Point center = m_ports[(port.endpoint, port.direction)];
            bool input = port.direction == GraphPortDirection.Input;
            double width = box.Width - 2 * SOCKET_INSET;
            if (!collapsed)
            {
                DrawLabel(
                    context,
                    port.label,
                    new Point(box.Left + SOCKET_INSET, center.Y),
                    node.compact ? "EditorSecondaryTextBrush" : "EditorTextBrush",
                    width,
                    input ? TextAlignment.Left : TextAlignment.Right,
                    centerVertically: true,
                    fontSize: node.compact ? 11 : 13
                );
            }
            IBrush socket = Brush(port.brushResource);
            bool connected = input ? m_edges.Any(edge => edge.input == port.endpoint) : m_edges.Any(edge => edge.output == port.endpoint);
            bool highlighted = m_hoveredPort == port || TryGetConnection(port, out _, out _);
            double radius = node.compact ? 2.5 : 4.5;
            context.DrawEllipse(
                connected ? socket : Brush("EditorPanelBrush"),
                new Pen(socket, highlighted ? 2.5 : 1.5),
                center,
                radius,
                radius
            );
        }
    }

    private void DrawGroups(DrawingContext context)
    {
        foreach (Group group in m_groups)
        {
            Rect[] members = m_nodes.Where(node => group.members.Contains(node.record.id)).Select(NodeBounds).ToArray();
            if (members.Length == 0)
            {
                continue;
            }
            double left = members.Min(static box => box.Left) - 12;
            double top = members.Min(static box => box.Top) - 34;
            double right = members.Max(static box => box.Right) + 12;
            double bottom = members.Max(static box => box.Bottom) + 12;
            var box = new Rect(left, top, right - left, bottom - top);
            context.DrawRectangle(Brush("EditorInlineBrush"), new Pen(Brush("EditorControlBorderBrush")), box, 6, 6);
            DrawLabel(context, group.title, new Point(left + 9, top + 8), "EditorSecondaryTextBrush", box.Width - 18);
        }
    }

    private void DrawLabel(
        DrawingContext context,
        string label,
        Point position,
        string color,
        double width,
        TextAlignment alignment = TextAlignment.Left,
        bool centerVertically = false,
        double fontSize = 13
    ) {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, fontSize, Brush(color))
        {
            MaxTextWidth = width,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignment
        };
        context.DrawText(text, centerVertically ? new Point(position.X, position.Y - text.Height / 2) : position);
    }

    private static double NodeHeaderHeight(Node node) => node.compact ? 26 : HEADER_HEIGHT;

    private static double NodePortHeight(Node node) => node.compact ? COMPACT_PORT_HEIGHT : PORT_HEIGHT;

    private static void DrawEdge(
        DrawingContext context,
        Point output,
        Point input,
        IBrush stroke,
        double thickness = 2
    ) => context.DrawGeometry(null, new Pen(stroke, thickness), EdgeGeometry(output, input));

    private static StreamGeometry EdgeGeometry(
        Point output,
        Point input
    ) {
        double handle = Math.Max(48, Math.Abs(input.X - output.X) / 2);
        var path = new StreamGeometry();
        using StreamGeometryContext geometry = path.Open();
        geometry.BeginFigure(output, false);
        geometry.CubicBezierTo(output + new Vector(handle, 0), input - new Vector(handle, 0), input);
        geometry.EndFigure(false);
        return path;
    }

    internal sealed record Port(
        GraphEndpoint endpoint,
        GraphPortDirection direction,
        string label,
        string typeLabel,
        string brushResource
    );

    internal sealed record Node(
        GraphNodeRecord record,
        string title,
        Port[] ports,
        Control? fields,
        IBrush? headerAccent = null,
        bool isDefaultState = false,
        bool compact = false
    );

    internal sealed record Group(
        string title,
        IReadOnlySet<GraphNodeID> members
    );
}
