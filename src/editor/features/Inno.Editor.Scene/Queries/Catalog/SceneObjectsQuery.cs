using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/objects")]
internal sealed class SceneObjectsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetObjects(context.target, context.offset, context.count);
}
