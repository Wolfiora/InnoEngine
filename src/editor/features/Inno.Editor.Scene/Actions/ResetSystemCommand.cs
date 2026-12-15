using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.RESET_SYSTEM,
    priority: 100,
    transactional = true,
    description = "Resets the target game systems to their default property values."
)]
internal sealed class ResetSystemCommand(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Availability(edits.CheckResetElements(targets, SceneObjectKind.System))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose current systems.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is { } targets
           ? m_outcome.Complete(edits.ResetSystemsAsync(targets, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose current systems.");
}
