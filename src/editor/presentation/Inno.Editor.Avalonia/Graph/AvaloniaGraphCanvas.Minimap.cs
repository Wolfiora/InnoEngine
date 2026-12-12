using System;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Core.Collections;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaGraphCanvas
{
    private static readonly ImmutableBlurEffect MINIMAP_BLUR = new(3);
    private bool m_minimapHovered;

    private void SetMinimapHover(bool hovered)
    {
        if (m_minimapHovered != hovered)
        {
            m_minimapHovered = hovered;
            m_minimap?.InvalidateVisual();
        }
    }

    private Rect MinimapBounds()
    {
        double width = Math.Min(164, Bounds.Width / 3);
        double height = Math.Min(102, Bounds.Height / 3);
        return width < 64 || height < 44 ? default : new Rect(Bounds.Width - width - 12, 12, width, height);
    }

    private Rect GraphBounds()
    {
        Rect bounds = NodeBounds(m_nodes[0]);
        foreach (Node node in m_nodes.AsSpan(1))
        {
            bounds = bounds.Union(NodeBounds(node));
        }
        return bounds;
    }

    private void DrawMinimap(DrawingContext context)
    {
        Rect map = MinimapBounds();
        if (m_nodes.Length == 0 || map.Width == 0)
        {
            return;
        }

        GraphPosition viewStart = ToGraph(default);
        GraphPosition viewEnd = ToGraph(new Point(Bounds.Width, Bounds.Height));
        var viewport = new Rect(viewStart.x, viewStart.y, viewEnd.x - viewStart.x, viewEnd.y - viewStart.y);
        Rect world = GraphBounds().Union(viewport);
        double scale = Math.Min((map.Width - 16) / world.Width, (map.Height - 16) / world.Height);
        Vector offset = map.Center - new Point(world.Center.X * scale, world.Center.Y * scale);

        using DrawingContext.PushedState opacity = context.PushOpacity(m_minimapHovered ? 0.32 : 0.94);
        if (m_minimapHovered)
        {
            using DrawingContext.PushedState blur = context.PushEffect(MINIMAP_BLUR, map);
            DrawMapContents();
        }
        else
        {
            DrawMapContents();
        }

        void DrawMapContents()
        {
            context.DrawRectangle(Brush("EditorInlineBrush"), new Pen(Brush("EditorControlBorderBrush")), map, 6, 6);
            foreach (Node node in m_nodes)
            {
                Rect box = Project(NodeBounds(node));
                IBrush brush = Brush(selectedNodes.Contains(node.record.id) ? "EditorFocusBrush" : "EditorSecondaryTextBrush");
                context.FillRectangle(brush, new Rect(box.X, box.Y, Math.Max(1, box.Width), Math.Max(1, box.Height)), 1);
            }
            context.DrawRectangle(null, new Pen(Brush("EditorFocusBrush"), 1.25), Project(viewport), 2, 2);
        }

        Rect Project(Rect box) => new(box.X * scale + offset.X, box.Y * scale + offset.Y, box.Width * scale, box.Height * scale);
    }
}
