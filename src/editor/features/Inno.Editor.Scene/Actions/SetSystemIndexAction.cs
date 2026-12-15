using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_SYSTEM_INDEX,
    transactional = true,
    description = "Moves the target game system to another position in its scene."
)]
internal sealed class SetSystemIndexAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<int>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Availability(edits.CheckIndex(target, SceneObjectKind.System, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current system.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot target]
           ? Complete(edits.SetSystemIndexAsync(target, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current system.");
}
