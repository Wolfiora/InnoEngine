using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_TRANSFORM,
    transactional = true,
    description = "Assigns position, rotation or scale on the target game object transform."
)]
internal sealed class SetSceneTransformAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<SceneTransformAssignment>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, SceneTransformAssignment> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Availability(edits.CheckTransform(target, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Select one current transform.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, SceneTransformAssignment> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Complete(edits.SetTransformAsync(target, context.argument, context.operationID, context.cancellationToken), [target.reference])
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Select one current transform.");
}
