using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/references", description = "Lists direct consumers of the indexed asset path.")]
internal sealed class AssetReferencesQuery(AssetEditingModule assets) : EditorQuery<string, AssetLink[]>
{
    /// <inheritdoc/>
    protected override AssetLink[] Capture(EditorQueryContext<string> context)
        => assets.Links(context.argument, incoming: true).Skip(context.offset).Take(context.count).ToArray();
}
