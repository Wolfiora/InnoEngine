using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/scenes")]
internal sealed class SceneScenesQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneObjectSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneObjectSnapshot> Capture(EditorQueryContext context)
        => scenes.GetScenes(context.offset, context.count);
}
