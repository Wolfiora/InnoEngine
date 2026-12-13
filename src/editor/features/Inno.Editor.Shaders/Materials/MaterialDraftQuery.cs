using System;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorQuery("material/draft", description = "Copies an open Material source and its expected revision for editing.")]
internal sealed class MaterialDraftQuery(MaterialDocuments documents) : EditorQuery<Guid, AssetDraftAssignment>
{
    /// <inheritdoc/>
    protected override AssetDraftAssignment Capture(EditorQueryContext<Guid> context)
        => documents.CaptureDraft(context.argument);
}
