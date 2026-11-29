using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "scene/components",
    description = "Lists the components on the target game object with their stable references."
)]
internal sealed class SceneComponentsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetComponents(context.target, context.offset, context.count);
}
