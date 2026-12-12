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
        EditorObjectReference target = EditorObjectReference.Capture(context.target);
        _ = documents.Open(context.target.assetPath);
        return actions.Execute(new EditorActionRequest("editor/select", [target]), context.cancellationToken);
    }
}
