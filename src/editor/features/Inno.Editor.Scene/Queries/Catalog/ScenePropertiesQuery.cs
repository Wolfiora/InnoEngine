using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/properties")]
internal sealed class ScenePropertiesQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<ScenePropertySnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<ScenePropertySnapshot> Capture(EditorQueryContext context)
        => scenes.GetProperties(context.target, context.offset, context.count);
}
