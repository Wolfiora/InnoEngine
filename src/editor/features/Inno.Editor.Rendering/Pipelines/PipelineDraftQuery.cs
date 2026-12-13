using System;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Rendering;

[EditorQuery("pipeline/draft", description = "Copies an open Pipeline source and its expected revision for editing.")]
internal sealed class PipelineDraftQuery(PipelineDocuments documents) : EditorQuery<Guid, AssetDraftAssignment>
{
    /// <inheritdoc/>
    protected override AssetDraftAssignment Capture(EditorQueryContext<Guid> context)
        => documents.drafts.CaptureDraft(context.argument);
}
