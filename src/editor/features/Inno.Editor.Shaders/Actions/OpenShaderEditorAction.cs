using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[EditorAction(
    "editor/open",
    priority: 1000,
    description = "Opens the target shader asset in the Shader Editor."
)]
internal sealed class OpenShaderEditorAction(
    ShaderDocuments documents,
    AssetPipeline assets
) : EditorAction<ShaderAsset>
{
    /// <summary>
    /// Evaluates the operation's current availability and presentation state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext<ShaderAsset> context) => EditorActionAvailability.available;

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<ShaderAsset> context)
    {
        if (!assets.TryGetFileSystemEntry(context.target.assetPath, out AssetFileEntry entry))
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The shader source is unavailable.");
        }
        _ = documents.Open(entry);
        return EditorActionResult.Success(EditorObjectReference.Capture(entry));
    }
}
