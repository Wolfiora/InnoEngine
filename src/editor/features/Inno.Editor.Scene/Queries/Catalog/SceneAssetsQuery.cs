using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery(
    "scene/assets",
    description = "Lists project-scoped assets with stable property references and session-bound scene open targets."
)]
internal sealed class SceneAssetsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneAssetSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneAssetSnapshot> Capture(EditorQueryContext context)
        => scenes.GetAssets(context.offset, context.count);
}
