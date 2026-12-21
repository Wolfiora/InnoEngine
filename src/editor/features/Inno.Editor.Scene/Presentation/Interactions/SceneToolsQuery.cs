using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/tools", description = "Lists tools and the selection for a scene viewport ID.")]
internal sealed class SceneToolsQuery(SceneQueries queries) : EditorQuery<string, SceneChoices>
{
    /// <inheritdoc/>
    protected override SceneChoices Capture(EditorQueryContext<string> context)
    {
        SceneViewport view = queries.GetViewport(context.argument);
        return new SceneChoices(
            view.sceneID,
            view.toolID,
            view.tools.Select(item => new SceneChoice(item.id, item.label)).ToArray(),
            view.sample.size.x,
            view.sample.size.y
        );
    }
}
