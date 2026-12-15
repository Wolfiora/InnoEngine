using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;

using EngineMatrix = Inno.Core.Mathematics.Matrix;
using EngineVector3 = Inno.Core.Mathematics.Vector3;
using EngineVector4 = Inno.Core.Mathematics.Vector4;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport
{
    private ContextMenu? m_gizmoMenu;

    private void UpdateGizmos(
        EditorRenderingModule rendering,
        int width,
        int height
    ) {
        if (m_gizmos is null)
        {
            return;
        }
        if (!rendering.TryGetManipulationSpace(m_viewportID, out EditorViewportManipulationSpace space))
        {
            ClearGizmos();
            return;
        }
        m_gizmos.Update(rendering.CollectGizmos(m_viewportID, width, height), space.projectionMatrix * space.viewMatrix, imageRegion);
        m_gizmos.IsVisible = true;
    }

    private void ClearGizmos()
    {
        if (m_gizmos is not null)
        {
            m_gizmos.IsVisible = false;
            m_gizmos.Clear();
        }
        m_gizmoMenu?.Close();
        m_gizmoMenu = null;
    }

    private bool SelectGizmo(Point position)
    {
        if (m_gizmos is not { IsVisible: true } || !imageRegion.Contains(position))
        {
            return false;
        }
        if (!m_interactions.TryGetModule(out SceneQueries? queries) || queries is null)
        {
            return false;
        }
        List<SceneObjectSnapshot> owners = [];
        foreach (EditorObjectReference reference in m_gizmos.HitTestIcons(position).Distinct())
        {
            if (queries.FindHierarchyTarget(reference) is { kind: SceneObjectKind.Object } owner)
            {
                owners.Add(owner);
            }
        }
        if (owners.Count == 0)
        {
            return false;
        }
        if (owners.Count == 1)
        {
            return SelectGizmoOwner(owners[0].reference);
        }

        m_gizmoMenu?.Close();
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        foreach (SceneObjectSnapshot owner in owners)
        {
            EditorObjectReference reference = owner.reference;
            var item = new MenuItem { Header = owner.name };
            item.Click += (
                _,
                _
            ) => SelectGizmoOwner(reference);
            menu.Items.Add(item);
        }
        m_gizmoMenu = menu;
        menu.Open(this);
        return true;
    }

    private bool SelectGizmoOwner(EditorObjectReference reference)
        => m_interactions.TrySetSelection([reference], reference);

    private sealed class GizmoOverlay : Control
    {
        private const double ICON_SIZE = 24;
        private const double HIT_RADIUS = 20;
        private const string UNKNOWN_GLYPH = "\uf059";
        private static readonly Pen LINE = new(Brushes.White, 2.5);
        private static readonly Pen SHADOW = new(new ImmutableSolidColorBrush(Color.FromArgb(192, 0, 0, 0)), 3.5);
        private static readonly Vector SHADOW_OFFSET = new(1, 1);
        private readonly List<(Point start, Point end)> m_lines = [];
        private readonly List<(Point center, EditorObjectReference owner, string glyph)> m_icons = [];
        private Rect m_region;

        /// <inheritdoc/>
        public override void Render(DrawingContext context)
        {
            using DrawingContext.PushedState clip = context.PushClip(m_region);
            foreach ((Point start, Point end) in m_lines)
            {
                context.DrawLine(SHADOW, start + SHADOW_OFFSET, end + SHADOW_OFFSET);
                context.DrawLine(LINE, start, end);
            }
            if (
                m_icons.Count == 0
                || !this.TryFindResource("EditorIconFont", ActualThemeVariant, out object? resource)
                || resource is not FontFamily font
            ) {
                return;
            }
            var typeface = new Typeface(font, weight: FontWeight.Black);
            foreach ((Point center, _, string glyph) in m_icons)
            {
                var text = new FormattedText(
                    glyph,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    ICON_SIZE,
                    Brushes.White
                );
                Point origin = center - new Vector(text.Width * 0.5, text.Height * 0.5);
                text.SetForegroundBrush(Brushes.Black);
                context.DrawText(text, origin + SHADOW_OFFSET);
                text.SetForegroundBrush(Brushes.White);
                context.DrawText(text, origin);
            }
        }

        internal void Update(
            EditorGizmoFrame frame,
            EngineMatrix worldToClip,
            Rect region
        ) {
            bool hadGeometry = m_icons.Count != 0 || m_lines.Count != 0;
            m_region = region;
            m_lines.Clear();
            m_icons.Clear();
            foreach (EditorGizmoLine line in frame.lines)
            {
                if (TryProject(line.start, out Point start) && TryProject(line.end, out Point end))
                {
                    m_lines.Add((start, end));
                }
            }
            foreach (EditorGizmoIcon icon in frame.icons)
            {
                if (icon.owner.runtimeIdentity is { } runtime && icon.owner.persistentID != Guid.Empty
                    && TryProject(icon.position, out Point center)
                ) {
                    var owner = new EditorObjectReference(runtime, icon.owner.persistentID);
                    m_icons.Add((center, owner, ResolveGlyph(icon.iconID)));
                }
            }
            if (hadGeometry || m_icons.Count != 0 || m_lines.Count != 0)
            {
                InvalidateVisual();
            }

            bool TryProject(
                EngineVector3 world,
                out Point position
            ) {
                EngineVector4 clip = EngineVector4.Transform(new EngineVector4(world.x, world.y, world.z, 1f), worldToClip);
                position = default;
                if (clip.w <= 0.000001f)
                {
                    return false;
                }
                position = new Point(
                    region.X + (clip.x / clip.w + 1f) * region.Width * 0.5,
                    region.Y + (1f - clip.y / clip.w) * region.Height * 0.5
                );
                return double.IsFinite(position.X) && double.IsFinite(position.Y);
            }
        }

        internal IEnumerable<EditorObjectReference> HitTestIcons(Point position)
            => m_icons.Where(icon =>
            {
                Point offset = icon.center - position;
                return offset.X * offset.X + offset.Y * offset.Y <= HIT_RADIUS * HIT_RADIUS;
            }).Select(static icon => icon.owner);

        internal void Clear()
        {
            if (m_lines.Count == 0 && m_icons.Count == 0)
            {
                return;
            }
            m_lines.Clear();
            m_icons.Clear();
            InvalidateVisual();
        }

        private static string ResolveGlyph(string id)
        {
            string stableID = id switch
            {
                "camera" => IconIDs.CAMERA,
                "light" => IconIDs.LIGHT,
                "canvas" => IconIDs.CANVAS,
                _ => id
            };
            return EditorIcon.IsBuiltIn(stableID) ? EditorIcon.Resolve(stableID).glyph : UNKNOWN_GLYPH;
        }
    }
}
