using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.REMOVE_SYSTEM,
    priority: 100,
    transactional = true,
    description = "Removes the target system from its scene."
)]
internal sealed class RemoveSystemAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Availability(edits.CheckRemoveElements([target], SceneObjectKind.System))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current system.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Complete(edits.RemoveSystemAsync(target, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current system.");
}
