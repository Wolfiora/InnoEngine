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
        EditorObjectReference target = EditorObjectReference.Capture(context.target);
        _ = documents.Open(context.target.assetPath);
        return actions.Execute(new EditorActionRequest("editor/select", [target]), context.cancellationToken);
    }
}
