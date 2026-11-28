using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorAction("shader/reload", ShaderEditorCanvas.C_AREA)]
internal sealed class ReloadShaderSource(
    ShaderEditorWorkspace documents,
    IEditorDocumentService documentService
) : ShaderSelectionAction(documents)
{
    /// <summary>
    /// Gets whether needs selection is active for the current instance.
    /// </summary>
    protected override bool needsSelection => false;

    /// <summary>
    /// Gets whether writes is active for the current instance.
    /// </summary>
    protected override bool writes => false;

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
        => documentService.Revert(documents.Open(context.target).source.documentID)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Failed, "The shader document could not be reloaded.");
}
