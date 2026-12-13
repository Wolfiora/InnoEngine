using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/data-draft", description = "Reads serialized data asset properties and their open draft revision.")]
internal sealed class DataAssetDraftQuery(DataAssetDocuments documents) : EditorQuery<Guid, DataAssetInspection>
{
    /// <inheritdoc/>
    protected override DataAssetInspection Capture(EditorQueryContext<Guid> context)
        => documents.Inspect(context.argument) with { assetType = null };
}
