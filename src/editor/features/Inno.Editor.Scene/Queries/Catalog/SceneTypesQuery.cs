using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/types")]
internal sealed class SceneTypesQuery(SceneQueries scenes) : EditorQuery<SceneObjectKind, IReadOnlyList<SceneTypeSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneTypeSnapshot> Capture(EditorQueryContext<SceneObjectKind> context)
        => scenes.GetTypes(context.argument, context.offset, context.count);
}
