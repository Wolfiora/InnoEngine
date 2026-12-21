using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/dependencies", description = "Lists direct runtime and source dependencies of the indexed asset path.")]
internal sealed class AssetDependenciesQuery(AssetEditingModule assets) : EditorQuery<string, AssetLink[]>
{
    /// <inheritdoc/>
    protected override AssetLink[] Capture(EditorQueryContext<string> context)
        => assets.Links(context.argument, incoming: false).Skip(context.offset).Take(context.count).ToArray();
}
