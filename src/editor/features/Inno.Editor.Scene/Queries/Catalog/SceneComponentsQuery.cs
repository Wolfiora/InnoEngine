using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/components")]
internal sealed class SceneComponentsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetComponents(context.target, context.offset, context.count);
}
