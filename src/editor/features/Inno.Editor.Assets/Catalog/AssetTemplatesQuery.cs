using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/templates", description = "Lists available creation templates for file-browser/create-asset.")]
internal sealed class AssetTemplatesQuery(AssetEditingModule assets) : EditorQuery<AssetTemplate[]>
{
    /// <inheritdoc/>
    protected override AssetTemplate[] Capture(EditorQueryContext context)
        => assets.creationTemplates.OrderBy(item => item.id, StringComparer.Ordinal)
            .Skip(context.offset)
            .Take(context.count)
            .Select(item => new AssetTemplate(item.id, item.menuPath, item.extension, item.defaultName))
            .ToArray();
}

internal sealed record AssetTemplate(
    string id,
    string menuPath,
    string extension,
    string defaultName
);
