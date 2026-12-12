using System;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.EDIT_SOURCE_TEXT,
    transactional = true,
    description = "Edits the open ShaderSource text draft without saving its source."
)]
internal sealed class EditShaderFunctionAction(ShaderFunctionDocuments documents) : EditorArgumentAction<AssetDraftEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
        => documents.drafts.ApplyEdit(
            context.argument,
            context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N"),
            context.cancellationToken
        );
}
