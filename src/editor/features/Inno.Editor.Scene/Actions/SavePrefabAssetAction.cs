using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SAVE_PREFAB_ASSET,
    description = "Saves the target game object as a new prefab asset in a project folder."
)]
internal sealed class SavePrefabAssetAction(
    SceneQueries queries,
    SceneEdits edits
) : SceneEditAction<string>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, string> context)
        => Availability(edits.CheckSaveAsset(context.targets.Count == 1 ? Find(context.target) : null, SceneObjectKind.Object));

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, string> context)
        => Find(context.target) is { } target
           ? Complete(edits.SavePrefabAssetAsync(target, context.argument, overwrite: false, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The prefab root has retired.");
}
