using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Core.Graphs;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaGraphCanvas
{
    private const double FIELD_PADDING = 8;
    private const double SOCKET_HEIGHT = 15;
    private const double DISCLOSURE_SIZE = 22;
    private readonly Canvas m_fields = new();
    private readonly HashSet<GraphNodeID> m_collapsedNodes = [];
    private readonly Dictionary<GraphNodeID, Button> m_disclosures = [];
    private DrawingLayer? m_canvasDrawing;
    private DrawingLayer? m_minimap;

    private void InitializeLayers()
    {
        Background = Brushes.Transparent;
        m_canvasDrawing = new DrawingLayer(DrawCanvas);
        m_minimap = new DrawingLayer(DrawMinimap);
        Children.Add(m_canvasDrawing);
        Children.Add(m_fields);
        Children.Add(m_minimap);
    }

    private void PresentFields(Node[] previousNodes)
    {
        Control? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        Node? focusedNode = focused is null ? null : Array.Find(previousNodes, node => node.fields?.IsVisualAncestorOf(focused) == true);
        int caret = (focused as TextBox)?.CaretIndex ?? 0;
        HashSet<GraphNodeID> live = m_nodes.Select(static node => node.record.id).ToHashSet();
        m_collapsedNodes.IntersectWith(live);
        foreach (GraphNodeID id in m_disclosures.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            m_fields.Children.Remove(m_disclosures[id]);
            m_disclosures.Remove(id);
        }
        foreach (Control control in m_fields.Children.Where(static child => !child.Classes.Contains("graph-disclosure")).ToArray())
        {
            m_fields.Children.Remove(control);
        }
        foreach (Node node in m_nodes)
        {
            if (!m_disclosures.ContainsKey(node.record.id))
            {
                m_disclosures.Add(node.record.id, AddDisclosure(node.record.id));
            }
            if (node.fields is not { } fields)
            {
                continue;
            }
            fields.Width = NODE_WIDTH - 2 * SOCKET_INSET;
            fields.RenderTransformOrigin = RelativePoint.TopLeft;
            fields.RenderTransform = new ScaleTransform();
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
            m_fields.Children.Add(fields);
            fields.Measure(new Size(fields.Width, double.PositiveInfinity));
        }
        if (focusedNode is not null && focused is not null && AutomationProperties.GetName(focused) is { } name
            && Array.Find(m_nodes, node => node.record.id == focusedNode.record.id)?.fields is { } replacement
        ) {
            Control? field = replacement.GetVisualDescendants().OfType<Control>()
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
            if (m_disclosures.TryGetValue(id, out Button? disclosure))
            {
                string label = collapsed ? $"Expand {node.title}" : $"Collapse {node.title}";
                disclosure.Content = collapsed ? "›" : "⌄";
                AutomationProperties.SetName(disclosure, label);
                ToolTip.SetTip(disclosure, label);
                PlaceControl(disclosure, box.Left + 4, box.Top + (HEADER_HEIGHT - DISCLOSURE_SIZE) / 2);
            }
            if (node.fields is not { } fields)
            {
                continue;
            }
            fields.IsVisible = !collapsed;
            if (!collapsed)
            {
                fields.Measure(new Size(fields.Width, double.PositiveInfinity));
            }
            int outputs = node.ports.Count(static port => port.direction == GraphPortDirection.Output);
            double x = box.Left + SOCKET_INSET;
            double y = box.Top + HEADER_HEIGHT + outputs * PORT_HEIGHT + FIELD_PADDING / 2;
            PlaceControl(fields, x, y);
        }
        m_ports = PortPositions();
        InvalidateCanvas();
    }

    private void InvalidateCanvas()
    {
        m_canvasDrawing?.InvalidateVisual();
        m_minimap?.InvalidateVisual();
    }

    private void SelectFieldNode(GraphNodeID id)
    {
        if (selectedNodes.Count != 1 || !selectedNodes.Contains(id))
        {
            SelectNodes([id]);
            selectionChanged?.Invoke();
        }
    }

    private Button AddDisclosure(GraphNodeID id)
    {
        var button = new Button
        {
            Classes = { "graph-disclosure" },
            Width = DISCLOSURE_SIZE,
            Height = DISCLOSURE_SIZE,
            RenderTransformOrigin = RelativePoint.TopLeft,
            RenderTransform = new ScaleTransform()
        };
        button.Click += (
            _,
            _
        ) =>
        {
            if (!m_collapsedNodes.Remove(id))
            {
                m_collapsedNodes.Add(id);
            }
            UpdateLayoutAndDrawing();
        };
        m_fields.Children.Add(button);
        return button;
    }

    private void PlaceControl(
        Control control,
        double x,
        double y
    ) {
        Canvas.SetLeft(control, x * m_state.zoom + m_state.pan.x);
        Canvas.SetTop(control, y * m_state.zoom + m_state.pan.y);
        ScaleTransform scale = (ScaleTransform)control.RenderTransform!;
        scale.ScaleX = m_state.zoom;
        scale.ScaleY = m_state.zoom;
    }

    private static double FieldHeight(Node node)
        => node.fields is { } fields ? fields.DesiredSize.Height + FIELD_PADDING : 0;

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
