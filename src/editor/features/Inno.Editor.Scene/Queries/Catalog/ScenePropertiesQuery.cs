using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "scene/properties",
    description = "Reads the serialized properties and value contracts of the target scene object, component or system."
)]
internal sealed class ScenePropertiesQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<ScenePropertySnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<ScenePropertySnapshot> Capture(EditorQueryContext context)
        => scenes.GetProperties(context.target, context.offset, context.count);
}
