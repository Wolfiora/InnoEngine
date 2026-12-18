using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;

using EngineVector2 = Inno.Core.Mathematics.Vector2;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport
{
    private ContextMenu? m_gizmoMenu;

    private void UpdateGizmos(
        EditorRenderingModule rendering,
        int width,
        int height
    ) {
        if (m_gizmos is null || m_surface is null)
        {
            return;
        }
        if (!rendering.TryGetManipulationSpace(m_viewportID, out EditorViewportManipulationSpace space))
        {
            ClearGizmos();
            return;
        }
        m_surface.projection.Update(
            rendering.CollectGizmos(m_viewportID, width, height),
            space.projectionMatrix * space.viewMatrix,
            new EngineVector2((float)imageRegion.Width, (float)imageRegion.Height)
        );
        m_gizmos.Update(m_surface.projection, imageRegion);
        m_gizmos.IsVisible = true;
    }

    private void ClearGizmos()
    {
        m_surface?.projection.Clear();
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
        var local = new EngineVector2((float)(position.X - imageRegion.X), (float)(position.Y - imageRegion.Y));
        IReadOnlyList<SceneObjectSnapshot> owners = m_surface?.projection.Pick(local, queries) ?? [];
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
            SceneOverlayProjection projection,
            Rect region
        ) {
            bool hadGeometry = m_icons.Count != 0 || m_lines.Count != 0;
            m_region = region;
            m_lines.Clear();
            m_icons.Clear();
            foreach ((EngineVector2 from, EngineVector2 to) in projection.lines)
            {
                m_lines.Add((new Point(region.X + from.x, region.Y + from.y), new Point(region.X + to.x, region.Y + to.y)));
            }
            foreach ((EngineVector2 position, EditorObjectReference owner, string icon) in projection.icons)
            {
                m_icons.Add((new Point(region.X + position.x, region.Y + position.y), owner, ResolveGlyph(icon)));
            }
            if (hadGeometry || m_icons.Count != 0 || m_lines.Count != 0)
            {
                InvalidateVisual();
            }
        }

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

        private static string ResolveGlyph(string id) => EditorIcon.IsBuiltIn(id) ? EditorIcon.Resolve(id).glyph : UNKNOWN_GLYPH;
    }
}
