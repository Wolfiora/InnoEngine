using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.DUPLICATE_GAME_OBJECT,
    transactional = true,
    description = "Duplicates each target GameObject subtree under the same parent with new identities as one History entry; "
                  + "references inside the subtree point at the duplicate."
)]
internal sealed class DuplicateGameObjectAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => CaptureTargets(context) is { } targets
           ? m_outcome.Availability(edits.CheckDuplicate(targets))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A duplicate source has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => CaptureTargets(context) is { } targets
           ? m_outcome.Complete(edits.DuplicateGameObjectsAsync(targets, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A duplicate source has retired.");

    private SceneObjectSnapshot[]? CaptureTargets(EditorActionContext<EditorObjectReference> context)
    {
        var targets = new SceneObjectSnapshot[context.targets.Count];
        for (int index = 0; index < targets.Length; index++)
        {
            if (context.targets[index] is not EditorObjectReference reference
                || queries.FindHierarchyTarget(reference) is not { } snapshot
            ) {
                return null;
            }
            targets[index] = snapshot;
        }
        return targets;
    }
}
