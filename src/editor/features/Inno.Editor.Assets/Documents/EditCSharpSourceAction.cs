using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    CSharpSourceDocuments.EDIT,
    transactional = true,
    description = "Replaces an open C# draft without saving its source."
)]
internal sealed class EditCSharpSourceAction(CSharpSourceDocuments documents) : EditorArgumentAction<AssetDraftEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
        => documents.drafts.ApplyEdit(
            context.argument,
            context.operationID == Guid.Empty ? null : $"gesture:{context.operationID:N}",
            context.cancellationToken
        );
}
