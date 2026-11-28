using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(ShaderActionIDs.C_RELOAD, transactional = true)]
internal sealed class ReloadShaderSource(
    ShaderDocuments documents,
    IEditorDocumentService documentService
) : EditorAction<AssetFileEntry>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<AssetFileEntry> context)
        => documents.TryGet(context.target, out _)
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "The Shader source is not open.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
        => documentService.Revert(documents.Open(context.target).documentID)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Failed, "The shader document could not be reloaded.");
}
