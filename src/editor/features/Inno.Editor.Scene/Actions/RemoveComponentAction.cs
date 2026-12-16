using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.REMOVE_COMPONENT,
    priority: 100,
    transactional = true,
    description = "Removes the target components from their game objects."
)]
internal sealed class RemoveComponentAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Availability(edits.CheckRemoveElements(targets, SceneObjectKind.Component))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A component has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Complete(edits.RemoveElementsAsync(targets, SceneObjectKind.Component, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A component has retired.");
}
