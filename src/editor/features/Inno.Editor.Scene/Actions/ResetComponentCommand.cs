using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.RESET_COMPONENT,
    priority: 100,
    transactional = true,
    description = "Resets the target components to their default property values."
)]
internal sealed class ResetComponentCommand(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Availability(edits.CheckResetElements(targets, SceneObjectKind.Component))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose current components.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Complete(edits.ResetComponentsAsync(targets, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose current components.");
}
