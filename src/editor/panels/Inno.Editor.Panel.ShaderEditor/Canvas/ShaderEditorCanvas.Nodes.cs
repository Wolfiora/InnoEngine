using System;
using System.Linq;
using System.Numerics;
using Inno.Core.Graphs;
using Inno.Editor.Graph.ImGui;
using Inno.Editor.ImGui;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    private void Node(
        EditorDrawList draw,
        GraphNodeRecord node,
        Vector2 mouse
    ) {
        (Vector2 min, Vector2 max) rect = Rect(node);
        if (rect.max.X < m_origin.X || rect.min.X > m_origin.X + m_size.X || rect.max.Y < m_origin.Y || rect.min.Y > m_origin.Y + m_size.Y)
        {
            return;
        }
        float zoom = canvas.zoom;
        if (!draft.layout.TryGetNode(node.id, out GraphCanvasNode? presentation))
        {
            return;
        }
        _ = view.DrawNode(
            draw,
            presentation,
            ImGuiApi.ToPackedColor(NodeHeaderColor(node)),
            canvas.selectedNodes.Contains(node.id),
            previewPosition: draft.pointer.previewPositions.TryGetValue(node.id, out GraphPosition preview) ? preview : null
        );
        ShaderNodePort[] nodePorts = draft.ports[node.id];
        if (UsesSplitPortLayout(nodePorts))
        {
            float divider = (rect.min.X + rect.max.X) * 0.5f;
            float padding = 7f * zoom;
            draw.Line(
                new Vector2(divider, rect.min.Y + C_HEADER * zoom + padding),
                new Vector2(divider, rect.max.Y - padding),
                Color(0.62f, 0.63f, 0.69f, EditorPalette.C_OPACITY_FAINT),
                1f
            );
        }
        foreach (ShaderNodePort port in nodePorts)
        {
            var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
            if (!TryPortPosition(endpoint, port.direction, out Vector2 point))
            {
                continue;
            }
            if (Vector2.DistanceSquared(point, mouse) <= 64f)
            {
                bool missing = draft.missingPorts.Contains(endpoint);
                bool optional = port.direction == GraphPortDirection.Input && !port.required;
                EditorUI.current.widgets.DrawTooltip(
                    port.type.id + (missing
                    ? " · missing port; reconnect explicitly"
                    : optional ? " · optional input" : port.direction == GraphPortDirection.Input ? " · required input" : string.Empty)
                );
            }
        }

        if (!draft.source.readOnly)
        {
            bool resizeHovered = ContainsResizeHandle(rect, ImGuiApi.GetMousePos());
            uint gripColor = Color(
                0.62f,
                0.63f,
                0.69f,
                resizeHovered || draft.resizingNode == node.id ? EditorPalette.C_OPACITY_EMPHASIZED : EditorPalette.C_OPACITY_MEDIUM
            );
            const float C_INSET = 4f;
            draw.Line(
                rect.max - new Vector2(C_RESIZE_HANDLE, C_INSET) * zoom,
                rect.max - new Vector2(C_INSET, C_RESIZE_HANDLE) * zoom,
                gripColor,
                1f
            );
            draw.Line(
                rect.max - new Vector2(C_RESIZE_HANDLE * 0.62f, C_INSET) * zoom,
                rect.max - new Vector2(C_INSET, C_RESIZE_HANDLE * 0.62f) * zoom,
                gripColor,
                1f
            );
        }

        if (draft.ports[node.id].Length == 0 && node.definitionID == ShaderGraphNodes.C_INPUT_DEFINITION_ID)
        {
            draw.Text(
                rect.min + new Vector2(12, C_HEADER + 8) * zoom,
                ImGuiApi.GetStyleColor(ImGuiCol.TextDisabled),
                "No caller inputs",
                (ImGuiApi.GetFontSize() * zoom) / ImGuiApi.GetFontSize()
            );
        }

        if (draft.nodeErrors.TryGetValue(node.id, out string? error))
        {
            draw.FilledCircle(new Vector2(rect.max.X - 14 * zoom, rect.min.Y + 16 * zoom), 4 * zoom, Color(1, 0.4f, 0.35f));
            if (Contains(rect, ImGuiApi.GetMousePos()))
            {
                EditorUI.current.widgets.DrawTooltip(error);
            }
        }
    }

    private void Grid(EditorDrawList draw) => view.DrawGrid(Color(0.105f, 0.115f, 0.135f));

    private void Groups(EditorDrawList draw)
    {
        foreach (ShaderGraphGroup group in draft.groups)
        {
            if (GroupRect(group) is not { } bounds)
            {
                continue;
            }
            Vector2 min = bounds.min;
            Vector2 max = bounds.max;
            bool selected = draft.selectedGroupID == group.id;
            Vector4 headerColor = GroupHeaderColor(group);
            Vector4 bodyColor = EditorPalette.WithOpacity(headerColor, EditorPalette.C_OPACITY_SOFT);
            Vector4 borderColor = selected ? new Vector4(0.65f, 0.47f, 0.88f, EditorPalette.C_OPACITY_OPAQUE) : new Vector4(
                MathF.Min(1f, headerColor.X * 1.22f),
                MathF.Min(1f, headerColor.Y * 1.22f),
                MathF.Min(1f, headerColor.Z * 1.22f),
                EditorPalette.C_OPACITY_EMPHASIZED
            );
            float headerHeight = C_HEADER * canvas.zoom;
            draw.FilledRectangle(min, max, ImGuiApi.ToPackedColor(bodyColor), 8 * canvas.zoom, false);
            draw.FilledRectangle(min, new Vector2(max.X, min.Y + headerHeight), ImGuiApi.ToPackedColor(headerColor), 8 * canvas.zoom, true);
            draw.Line(
                new Vector2(min.X, min.Y + headerHeight),
                new Vector2(max.X, min.Y + headerHeight),
                ImGuiApi.ToPackedColor(borderColor),
                1f
            );
            draw.Rectangle(min, max, ImGuiApi.ToPackedColor(borderColor), 8 * canvas.zoom, selected ? 2f : 1f);
            {
                draw.Text(
                    min + new Vector2(12, 7) * canvas.zoom,
                    ImGuiApi.GetStyleColor(ImGuiCol.Text),
                    group.title,
                    (ImGuiApi.GetFontSize() * canvas.zoom) / ImGuiApi.GetFontSize()
                );
            }
        }
    }

    private ShaderGraphGroup? HitGroupHeader(Vector2 point)
    {
        foreach (ShaderGraphGroup group in draft.groups.Reverse())
        {
            if (GroupRect(group) is { } bounds
                && point.X >= bounds.min.X
                && point.X <= bounds.max.X
                && point.Y >= bounds.min.Y
                && point.Y <= bounds.min.Y + 32f * canvas.zoom
            ) {
                return group;
            }
        }
        return null;
    }

    private (Vector2 min, Vector2 max)? GroupRect(ShaderGraphGroup group)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (string id in group.nodes)
        {
            if (controller.document.FindNode(new GraphNodeID(id)) is GraphNodeRecord node)
            {
                (Vector2 min, Vector2 max) rect = Rect(node);
                min = Vector2.Min(min, rect.min);
                max = Vector2.Max(max, rect.max);
            }
        }

        if (min.X == float.MaxValue)
        {
            return null;
        }
        return (min - new Vector2(20, 40) * canvas.zoom, max + new Vector2(20) * canvas.zoom);
    }
}
