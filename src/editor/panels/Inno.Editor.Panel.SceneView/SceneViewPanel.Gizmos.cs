using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Inno.Core.Identity;
using Inno.Editor.ImGui;
using Inno.Editor.Rendering;
using Inno.Scene;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using EngineMatrix = Inno.Core.Mathematics.Matrix;
using EngineVector3 = Inno.Core.Mathematics.Vector3;
using EngineVector4 = Inno.Core.Mathematics.Vector4;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.SceneView;

internal sealed partial class SceneViewPanel
{
    private IReadOnlyList<(Vector2 center, EditorGizmoIcon icon)> DrawGizmos(
        Vector2 minimum,
        Vector2 maximum
    ) {
        if (!m_rendering.TryGetManipulationSpace(C_VIEWPORT_ID, out EditorViewportManipulationSpace space))
        {
            return[];
        }
        int width = Math.Max(1, (int)(maximum.X - minimum.X));
        int height = Math.Max(1, (int)(maximum.Y - minimum.Y));
        EditorGizmoFrame frame = m_rendering.CollectGizmos(C_VIEWPORT_ID, width, height);
        EngineMatrix worldToClip = space.projectionMatrix * space.viewMatrix;
        EditorDrawList draw = Gui.GetDrawList();
        uint white = Gui.ToPackedColor(Vector4.One);
        uint outline = Gui.ToPackedColor(new Vector4(0f, 0f, 0f, 0.75f));
        foreach (EditorGizmoLine line in frame.lines)
        {
            if (!TryProject(line.start, out Vector2 start) || !TryProject(line.end, out Vector2 end))
            {
                continue;
            }
            Gui.DrawLine(start + Vector2.One, end + Vector2.One, outline, 3.5f);
            Gui.DrawLine(start, end, white, 2.5f);
        }

        float iconSize = 24f * EditorUI.current.widgets.style.zoom;
        List<(Vector2 center, EditorGizmoIcon icon)> displayIcons = [];
        foreach (EditorGizmoIcon icon in frame.icons)
        {
            if (!TryProject(icon.position, out Vector2 center))
            {
                continue;
            }
            displayIcons.Add((center, icon));
            string glyph = GizmoIconGlyph(icon.iconID);
            float fontScale = iconSize / Gui.GetFontSize();
            Vector2 size = Gui.MeasureText(glyph, fontScale);
            Vector2 origin = center - size * 0.5f;
            draw.Text(origin + Vector2.One, outline, glyph, fontScale);
            draw.Text(origin, white, glyph, fontScale);
        }

        return displayIcons;
        bool TryProject(
            EngineVector3 world,
            out Vector2 screen
        ) {
            EngineVector4 clip = EngineVector4.Transform(new EngineVector4(world.x, world.y, world.z, 1f), worldToClip);
            if (clip.w <= 0.000001f)
            {
                screen = default;
                return false;
            }

            screen = minimum + new Vector2((clip.x / clip.w + 1f) * width * 0.5f, (1f - clip.y / clip.w) * height * 0.5f);
            return float.IsFinite(screen.X) && float.IsFinite(screen.Y);
        }
    }

    private bool SelectGizmoIcons(
        IReadOnlyList<(Vector2 center, EditorGizmoIcon icon)> displayIcons,
        bool maySelect
    ) {
        bool iconClicked = false;
        if (maySelect)
        {
            Vector2 mouse = Gui.GetMousePos();
            float radius = 20f * EditorUI.current.widgets.style.zoom;
            Identity[] owners = displayIcons
                .Where(icon => Vector2.DistanceSquared(mouse, icon.center) <= radius * radius)
                .Select(static icon => icon.icon.owner)
                .DistinctBy(static owner => owner.persistentID)
                .ToArray();
            if (owners.Length == 1 && owners[0].Resolve<GameObject>() is { isDestroyed: false } owner)
            {
                _ = m_interactions.For("editor/global", owner).Select();
                iconClicked = true;
            }
            else if (owners.Length > 1)
            {
                m_popupGizmoOwners = owners;
                Gui.OpenPopup(C_GIZMO_CLUSTER_POPUP);
                iconClicked = true;
            }
        }

        DrawGizmoClusterPopup();
        return iconClicked;
    }

    private void DrawGizmoClusterPopup()
    {
        if (!Gui.BeginPopup(C_GIZMO_CLUSTER_POPUP))
        {
            return;
        }
        foreach (Identity identity in m_popupGizmoOwners)
        {
            GameObject? owner = identity.Resolve<GameObject>();
            if (owner is null || owner.isDestroyed)
            {
                continue;
            }
            string label = $"{owner.name}##{identity.runtimeIdentity}";
            if (!Gui.MenuItem(label, string.Empty, false, true))
            {
                continue;
            }
            _ = m_interactions.For("editor/global", owner).Select();
            Gui.CloseCurrentPopup();
            break;
        }

        Gui.EndPopup();
    }
}
