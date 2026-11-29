using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/systems")]
internal sealed class SceneSystemsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetSystems(context.target, context.offset, context.count);
}
