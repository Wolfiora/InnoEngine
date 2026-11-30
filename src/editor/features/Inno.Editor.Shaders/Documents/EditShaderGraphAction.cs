using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.C_EDIT_DRAFT,
    transactional = true,
    description = "Applies an edit to the open shader graph draft."
)]
internal sealed class EditShaderGraphAction(ShaderDocuments documents) : EditorArgumentAction<ShaderGraphEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<ShaderGraphEdit> context)
        => documents.ApplyEdit(context.argument, context.operationID, context.cancellationToken);
}
