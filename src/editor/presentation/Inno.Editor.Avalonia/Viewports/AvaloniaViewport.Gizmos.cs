using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Core.Identity;
using Inno.Editor.Annotations;
using Inno.Editor.Rendering;
using Inno.Scene;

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
        Identity[] owners = m_gizmos.HitTestIcons(position)
            .Where(static identity => identity.Resolve<GameObject>() is { isDestroyed: false })
            .DistinctBy(static identity => identity.runtimeIdentity)
            .ToArray();
        if (owners.Length == 0)
        {
            return false;
        }
        if (owners.Length == 1)
        {
            return SelectGizmoOwner(owners[0]);
        }

        m_gizmoMenu?.Close();
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        foreach (Identity identity in owners)
        {
            if (identity.Resolve<GameObject>() is not { isDestroyed: false } owner)
            {
                continue;
            }
            var item = new MenuItem { Header = owner.name };
            item.Click += (
                _,
                _
            ) => SelectGizmoOwner(identity);
            menu.Items.Add(item);
        }
        m_gizmoMenu = menu;
        menu.Open(this);
        return true;
    }

    private bool SelectGizmoOwner(Identity identity)
        => identity.Resolve<GameObject>() is { isDestroyed: false } owner && m_interactions.For("editor/global", owner).Select();

    private sealed class GizmoOverlay : Control
    {
        private const double ICON_SIZE = 24;
        private const double HIT_RADIUS = 20;
        private const string UNKNOWN_GLYPH = "\uf059";
        private readonly EditorIcons m_builtinIcons = new();
        private readonly Pen m_line = new(Brushes.White, 2.5);
        private readonly Pen m_shadow = new(new ImmutableSolidColorBrush(Color.FromArgb(192, 0, 0, 0)), 3.5);
        private readonly Vector m_shadowOffset = new(1, 1);
        private readonly List<(Point start, Point end)> m_lines = [];
        private readonly List<(Point center, Identity owner, string glyph)> m_icons = [];
        private Rect m_region;

        /// <inheritdoc/>
        public override void Render(DrawingContext context)
        {
            using DrawingContext.PushedState clip = context.PushClip(m_region);
            foreach ((Point start, Point end) in m_lines)
            {
                context.DrawLine(m_shadow, start + m_shadowOffset, end + m_shadowOffset);
                context.DrawLine(m_line, start, end);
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
                context.DrawText(text, origin + m_shadowOffset);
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
                if (TryProject(icon.position, out Point center))
                {
                    m_icons.Add((center, icon.owner, ResolveGlyph(icon.iconID)));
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
                EngineVector4 clip = new EngineVector4(world.x, world.y, world.z, 1f).Transform(worldToClip);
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

        internal IEnumerable<Identity> HitTestIcons(Point position)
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

        private string ResolveGlyph(string id)
        {
            string stableID = id switch
            {
                "camera" => IconIDs.CAMERA,
                "light" => IconIDs.LIGHT,
                "canvas" => IconIDs.CANVAS,
                _ => id
            };
            return m_builtinIcons.IsBuiltIn(stableID) ? m_builtinIcons.Resolve(stableID).glyph : UNKNOWN_GLYPH;
        }
    }
}
