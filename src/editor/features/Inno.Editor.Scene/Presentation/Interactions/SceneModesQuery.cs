using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/modes", description = "Lists modes and the selection for a scene viewport ID.")]
internal sealed class SceneModesQuery(SceneQueries queries) : EditorQuery<string, SceneChoices>
{
    /// <inheritdoc/>
    protected override SceneChoices Capture(EditorQueryContext<string> context)
    {
        SceneViewport view = queries.GetViewport(context.argument);
        return new SceneChoices(
            view.sceneID,
            view.modeID,
            view.modes.Select(item => new SceneChoice(item.id, item.label)).ToArray(),
            view.sample.size.x,
            view.sample.size.y
        );
    }
}
