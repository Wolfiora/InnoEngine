using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_SCENE_INDEX,
    transactional = true,
    description = "Moves the target scene to another position in the workspace scene order."
)]
internal sealed class SetSceneIndexAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<int>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Availability(edits.CheckIndex(target, SceneObjectKind.Scene, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Complete(edits.SetSceneIndexAsync(target, context.argument, context.cancellationToken), [target.reference])
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current scene.");
}
