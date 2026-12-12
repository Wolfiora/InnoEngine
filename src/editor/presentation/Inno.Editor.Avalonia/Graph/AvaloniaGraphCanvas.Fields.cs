using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Core.Collections;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaGraphCanvas
{
    private const double FIELD_PADDING = 8;
    private const double SOCKET_HEIGHT = 15;
    private const double DISCLOSURE_SIZE = 22;
    private readonly Canvas m_nodeLayers = new();
    private readonly HashSet<GraphNodeID> m_collapsedNodes = [];
    private readonly Dictionary<GraphNodeID, NodeLayer> m_layers = [];
    private DrawingLayer? m_canvasDrawing;
    private DrawingLayer? m_minimap;

    private void InitializeLayers()
    {
        Background = Brushes.Transparent;
        m_canvasDrawing = new DrawingLayer(DrawCanvas);
        m_minimap = new DrawingLayer(DrawMinimap);
        Children.Add(m_canvasDrawing);
        Children.Add(m_nodeLayers);
        Children.Add(m_minimap);
    }

    private void PresentFields(Node[] previousNodes)
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        Node? focusedNode = focused is null ? null : Array.Find(previousNodes, node => node.fields?.IsVisualAncestorOf(focused) == true);
        int caret = (focused as TextBox)?.CaretIndex ?? 0;
        HashSet<GraphNodeID> live = m_nodes.Select(static node => node.record.id).ToHashSet();
        m_collapsedNodes.IntersectWith(live);
        foreach (GraphNodeID id in m_layers.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            m_nodeLayers.Children.Remove(m_layers[id]);
            m_layers.Remove(id);
        }
        for (int index = 0; index < m_nodes.Length; index++)
        {
            Node node = m_nodes[index];
            if (!m_layers.TryGetValue(node.record.id, out NodeLayer? layer))
            {
                layer = new NodeLayer(this, node);
                m_layers.Add(node.record.id, layer);
                m_nodeLayers.Children.Add(layer);
            }
            if (layer.node.fields is { } previous)
            {
                layer.Children.Remove(previous);
            }
            layer.node = node;
            layer.ZIndex = index;
            if (node.fields is not { } fields)
            {
                continue;
            }
            fields.Width = NODE_WIDTH - 2 * SOCKET_INSET;
            fields.AddHandler(PointerPressedEvent, (
                _,
                args
            ) =>
            {
                if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                {
                    SelectFieldNode(node.record.id);
                }
            }, RoutingStrategies.Tunnel);
            layer.Children.Add(fields);
            fields.Measure(new Size(fields.Width, double.PositiveInfinity));
        }
        if (focusedNode is not null && focused is not null && AutomationProperties.GetName(focused) is { } name
            && Array.Find(m_nodes, node => node.record.id == focusedNode.record.id)?.fields is { } replacement
        ) {
            Control? field = replacement.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(control => control.GetType() == focused.GetType() && AutomationProperties.GetName(control) == name);
            if (field?.Focus() == true && field is TextBox input)
            {
                input.CaretIndex = Math.Min(caret, input.Text?.Length ?? 0);
            }
        }
    }

    private void UpdateLayoutAndDrawing()
    {
        foreach (Node node in m_nodes)
        {
            GraphNodeID id = node.record.id;
            bool collapsed = m_collapsedNodes.Contains(id);
            Rect box = NodeBounds(node);
            if (!m_layers.TryGetValue(id, out NodeLayer? layer))
            {
                continue;
            }
            string label = collapsed ? $"Expand {node.title}" : $"Collapse {node.title}";
            layer.disclosure.IsVisible = !directedEdges && !node.compact;
            AutomationProperties.SetName(layer.disclosure, label);
            ToolTip.SetTip(layer.disclosure, label);
            if (node.fields is not { } fields)
            {
                PlaceNodeLayer(layer, box);
                continue;
            }
            fields.IsVisible = !collapsed;
            if (!collapsed)
            {
                fields.Measure(new Size(fields.Width, double.PositiveInfinity));
            }
            int outputs = node.ports.Count(static port => port.direction == GraphPortDirection.Output);
            Canvas.SetLeft(fields, SOCKET_INSET);
            Canvas.SetTop(fields, NodeHeaderHeight(node) + outputs * NodePortHeight(node) + FIELD_PADDING / 2);
            PlaceNodeLayer(layer, NodeBounds(node));
        }
        m_ports = PortPositions();
        if (directedEdges)
        {
            LayoutDirectedEdges();
        }
        InvalidateCanvas();
    }

    private void InvalidateCanvas()
    {
        m_canvasDrawing?.InvalidateVisual();
        m_minimap?.InvalidateVisual();
        foreach (NodeLayer layer in m_layers.Values)
        {
            layer.drawing.InvalidateVisual();
        }
    }

    private void SelectFieldNode(GraphNodeID id)
    {
        if (selectedNodes.Count != 1 || !selectedNodes.Contains(id))
        {
            SelectNodes([id]);
            selectionChanged?.Invoke();
        }
    }

    private ToggleButton CreateDisclosure(GraphNodeID id)
    {
        var button = new ToggleButton
        {
            Classes = { "editor-section-disclosure" },
            Width = DISCLOSURE_SIZE,
            Height = DISCLOSURE_SIZE,
            IsChecked = !m_collapsedNodes.Contains(id)
        };
        button.IsCheckedChanged += (
            _,
            _
        ) =>
        {
            if (button.IsChecked == true)
            {
                m_collapsedNodes.Remove(id);
            }
            else
            {
                m_collapsedNodes.Add(id);
            }
            UpdateLayoutAndDrawing();
        };
        return button;
    }

    private void PlaceNodeLayer(
        NodeLayer layer,
        Rect box
    ) {
        Canvas.SetLeft(layer, box.Left * m_state.zoom + m_state.pan.x);
        Canvas.SetTop(layer, box.Top * m_state.zoom + m_state.pan.y);
        layer.Height = box.Height;
        layer.drawing.Height = box.Height + 2;
        ScaleTransform scale = (ScaleTransform)layer.RenderTransform!;
        scale.ScaleX = m_state.zoom;
        scale.ScaleY = m_state.zoom;
    }

    private bool IsCanvasSurface(object? source) => ReferenceEquals(source, this) || source is NodeLayer;

    private static double FieldHeight(Node node)
        => node.fields is { } fields ? fields.DesiredSize.Height + FIELD_PADDING : 0;

    private sealed class NodeLayer : Canvas
    {
        private readonly AvaloniaGraphCanvas m_owner;

        internal NodeLayer(
            AvaloniaGraphCanvas owner,
            Node node
        ) {
            m_owner = owner;
            this.node = node;
            Background = Brushes.Transparent;
            Width = NODE_WIDTH;
            RenderTransformOrigin = RelativePoint.TopLeft;
            RenderTransform = new ScaleTransform();
            this.drawing = new DrawingLayer(Draw) { Width = NODE_WIDTH + 2 * SOCKET_INSET };
            Canvas.SetLeft(drawing, -SOCKET_INSET);
            Canvas.SetTop(drawing, -1);
            this.disclosure = owner.CreateDisclosure(node.record.id);
            Canvas.SetLeft(disclosure, 4);
            Canvas.SetTop(disclosure, (HEADER_HEIGHT - DISCLOSURE_SIZE) / 2);
            Children.Add(drawing);
            Children.Add(disclosure);
        }

        internal Node node { get; set; }
        internal DrawingLayer drawing { get; }
        internal ToggleButton disclosure { get; }

        private void Draw(DrawingContext context)
        {
            Rect box = m_owner.NodeBounds(node);
            using DrawingContext.PushedState transform = context.PushTransform(
                Matrix.CreateTranslation(SOCKET_INSET - box.Left, 1 - box.Top)
            );
            m_owner.DrawNode(context, node);
        }
    }

    private sealed class DrawingLayer : Control
    {
        private readonly Action<DrawingContext> m_draw;

        internal DrawingLayer(Action<DrawingContext> draw)
        {
            m_draw = draw;
            IsHitTestVisible = false;
        }

        /// <inheritdoc/>
        public override void Render(DrawingContext context) => m_draw(context);
    }
}
