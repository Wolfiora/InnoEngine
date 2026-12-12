using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

[EditorAction(AssetActionIDs.OPEN, priority: 1000, description = "Opens the material in the Inspector.")]
internal sealed class OpenMaterialAction(
    MaterialDocuments documents,
    IEditorActions actions
) : EditorAction<MaterialAsset>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<MaterialAsset> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        _ = documents.Open(context.target.assetPath);
        EditorObjectReference target = documents.assets.TryGetFileSystemEntry(context.target.assetPath, out AssetFileEntry file)
                                       ? EditorObjectReference.Capture(file)
                                       : EditorObjectReference.Capture(context.target);
        return actions.Execute(new EditorActionRequest("editor/select", [target]), context.cancellationToken);
    }
}
