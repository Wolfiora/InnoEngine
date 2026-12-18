using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;

namespace Inno.Editor.Scene;

/// <summary>
/// Projects contributor geometry and resolves selectable icons in logical viewport coordinates.
/// </summary>
public sealed class SceneOverlayProjection
{
    private const float HIT_RADIUS = 20f;

    private readonly List<(Vector2 from, Vector2 to)> m_lines = [];
    private readonly List<(Vector2 position, EditorObjectReference owner, string icon)> m_icons = [];

    /// <summary>
    /// Gets clipped line endpoints in logical units.
    /// </summary>
    public IReadOnlyList<(Vector2 from, Vector2 to)> lines => m_lines;

    /// <summary>
    /// Gets visible icon centers and their current object references.
    /// </summary>
    public IReadOnlyList<(Vector2 position, EditorObjectReference owner, string icon)> icons => m_icons;

    /// <summary>
    /// Projects a submitted frame using its declared camera.
    /// </summary>
    /// <param name="frame">
    /// Borrowed contributor output.
    /// </param>
    /// <param name="worldToClip">
    /// Projection multiplied by view.
    /// </param>
    /// <param name="size">
    /// Logical size of the drawing surface.
    /// </param>
    public void Update(
        EditorGizmoFrame frame,
        Matrix worldToClip,
        Vector2 size
    ) {
        Clear();
        foreach (EditorGizmoLine line in frame.lines)
        {
            if (TryProject(line.start, out Vector2 start) && TryProject(line.end, out Vector2 end))
            {
                m_lines.Add((start, end));
            }
        }
        foreach (EditorGizmoIcon icon in frame.icons)
        {
            if (icon.owner.runtimeIdentity is { } runtime && icon.owner.persistentID != Guid.Empty
                && TryProject(icon.position, out Vector2 center)
            ) {
                m_icons.Add((center, new EditorObjectReference(runtime, icon.owner.persistentID), icon.iconID));
            }
        }

        bool TryProject(
            Vector3 world,
            out Vector2 position
        ) {
            Vector4 clip = Vector4.Transform(new Vector4(world.x, world.y, world.z, 1f), worldToClip);
            position = default;
            if (clip.w <= 0.000001f)
            {
                return false;
            }
            position = new Vector2((clip.x / clip.w + 1f) * size.x * 0.5f, (1f - clip.y / clip.w) * size.y * 0.5f);
            return float.IsFinite(position.x) && float.IsFinite(position.y);
        }
    }

    /// <summary>
    /// Finds unique, live owners under the pointer.
    /// </summary>
    /// <param name="position">
    /// Logical pointer position.
    /// </param>
    /// <param name="queries">
    /// Current scene resolver.
    /// </param>
    /// <returns>
    /// Matching object snapshots in contributor order.
    /// </returns>
    public IReadOnlyList<SceneObjectSnapshot> Pick(
        Vector2 position,
        SceneQueries queries
    ) => [.. m_icons.Where(icon => (icon.position - position).LengthSquared() <= HIT_RADIUS * HIT_RADIUS)
        .Select(static icon => icon.owner)
        .Distinct()
        .Select(queries.FindHierarchyTarget)
        .OfType<SceneObjectSnapshot>()
        .Where(static owner => owner.kind == SceneObjectKind.Object)];

    /// <summary>
    /// Discards the previous frame before retiring its owner.
    /// </summary>
    public void Clear()
    {
        m_lines.Clear();
        m_icons.Clear();
    }
}
