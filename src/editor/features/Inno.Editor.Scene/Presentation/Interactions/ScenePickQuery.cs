using System;
using System.Linq;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/pick", description = "Returns gizmo and document hits at a logical viewport position without selecting them.")]
internal sealed class ScenePickQuery(SceneQueries queries) : EditorQuery<ScenePointer, SceneHits>
{
    /// <inheritdoc/>
    protected override SceneHits Capture(EditorQueryContext<ScenePointer> context)
    {
        ScenePointer point = context.argument;
        SceneViewport view = queries.GetViewport(point.viewportID);
        Vector2 size = view.sample.size;
        if (point.x < 0 || point.y < 0 || point.x >= size.x || point.y >= size.y)
        {
            throw new ArgumentOutOfRangeException(nameof(context), "The point lies outside the current scene view.");
        }
        Guid? target = null;
        bool supported = view.frame?.TryPick(point.x / size.x, point.y / size.y, out target) == true;
        EditorObjectReference[] icons = view.projection.Pick(new Vector2(point.x, point.y), queries)
            .Select(item => item.reference)
            .ToArray();
        return new SceneHits(icons, supported, target);
    }
}

internal sealed record SceneHits(
    EditorObjectReference[] gizmos,
    bool hasRegions,
    Guid? target
);
