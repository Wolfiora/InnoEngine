using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorDrop(HierarchyInteractionIDs.C_FILE_BROWSER_AREA)]
internal sealed class OverwritePrefabAssetDropHandler : EditorDrop<GameObject, AssetFileEntry>
{
    /// <inheritdoc/>
    protected override EditorDropStatus Query(EditorDropContext<GameObject, AssetFileEntry> context)
        => context.interactions.Query(CreateRequest(context)).canExecute ? EditorDropStatus.Accept() : EditorDropStatus.rejected;

    /// <inheritdoc/>
    protected override EditorDropResult Drop(EditorDropContext<GameObject, AssetFileEntry> context)
    {
        if (!context.interactions.Execute(CreateRequest(context)).succeeded)
        {
            return EditorDropResult.rejected;
        }
        _ = context.interactions.For(context.area, context.target).Select();
        return EditorDropResult.Accepted(context.target);
    }

    private static EditorActionRequest CreateRequest(EditorDropContext<GameObject, AssetFileEntry> context)
        => context.interactions.CreateRequest(
            SceneActionIDs.C_OVERWRITE_PREFAB_ASSET,
            context.target.assetPath.ToString(),
            [EditorObjectReference.Capture(context.source)]
        );
}
