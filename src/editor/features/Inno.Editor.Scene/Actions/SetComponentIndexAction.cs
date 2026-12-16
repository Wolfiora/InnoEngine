using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_COMPONENT_INDEX,
    transactional = true,
    description = "Moves the target component to another position on its game object."
)]
internal sealed class SetComponentIndexAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<int>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Availability(edits.CheckIndex(target, SceneObjectKind.Component, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current component.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Complete(edits.SetComponentIndexAsync(target, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current component.");
}
