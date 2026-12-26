using System.Collections.Generic;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "scene/properties",
    description = "Reads the serialized properties and value contracts of the target scene object, component or system."
)]
internal sealed class ScenePropertiesQuery(SceneQueries scenes) : EditorAsyncQuery<IReadOnlyList<ScenePropertySnapshot>>
{
    /// <inheritdoc/>
    protected override Task<IReadOnlyList<ScenePropertySnapshot>> CaptureAsync(EditorQueryContext context)
        => scenes.ReadPropertiesAsync(context.target, context.offset, context.count);
}
