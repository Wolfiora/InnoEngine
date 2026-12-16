using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Rendering;

[EditorAction(AssetActionIDs.OPEN, priority: 1000, description = "Opens the render pipeline in the Inspector.")]
internal sealed class OpenPipelineAction(
    PipelineDocuments documents,
    IEditorActions actions
) : EditorAction<RenderPipelineAsset>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<RenderPipelineAsset> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        _ = documents.Open(context.target.assetPath);
        EditorObjectReference target = documents.assets.TryGetFileSystemEntry(context.target.assetPath, out AssetFileEntry file)
                                       ? EditorObjectReference.Capture(file)
                                       : EditorObjectReference.Capture(context.target);
        return actions.Execute(new EditorActionRequest("editor/select", [target]), context.cancellationToken);
    }
}
