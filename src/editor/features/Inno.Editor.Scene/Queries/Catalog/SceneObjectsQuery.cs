using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "scene/objects",
    description = "Lists game objects in the workspace or under the target, with stable references and hierarchy data."
)]
internal sealed class SceneObjectsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetObjects(context.target, context.offset, context.count);
}
