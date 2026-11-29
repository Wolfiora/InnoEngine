using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("scene/assets")]
internal sealed class SceneAssetsQuery(SceneQueries scenes) : EditorQuery<IReadOnlyList<SceneAssetSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<SceneAssetSnapshot> Capture(EditorQueryContext context)
        => scenes.GetAssets(context.offset, context.count);
}
