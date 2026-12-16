using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.OVERWRITE_PREFAB_ASSET,
    description = "Overwrites an existing prefab asset with the target game object while keeping the asset identity."
)]
internal sealed class OverwritePrefabAssetAction(
    SceneQueries queries,
    SceneEdits edits
) : SceneEditAction<string>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, string> context)
        => Availability(
            edits.CheckSaveAsset(
                context.targets.Count == 1 ? Find(context.target) : null,
                SceneObjectKind.Object,
                context.argument
            )
        );

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, string> context)
        => Find(context.target) is { } target
           ? Complete(edits.SavePrefabAssetAsync(target, context.argument, overwrite: true, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The prefab root has retired.");
}
