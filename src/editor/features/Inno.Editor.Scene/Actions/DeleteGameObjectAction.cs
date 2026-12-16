using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.DELETE_GAME_OBJECT,
    priority: 100,
    transactional = true,
    description = "Deletes the targeted object subtrees."
)]
internal sealed class DeleteGameObjectAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => FindTargets(context) is { } targets
           ? m_outcome.Availability(edits.CheckDeleteGameObjects(targets))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A deletion target has retired.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<EditorObjectReference> context)
        => queries.FindHierarchyTarget(context.target) is { kind: SceneObjectKind.Object }
           ? EditorActionPresentation.visible
           : EditorActionPresentation.hidden;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => FindTargets(context) is { } targets
           ? m_outcome.Complete(edits.DeleteGameObjectsAsync(targets, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A deletion target has retired.");

    private SceneObjectSnapshot[]? FindTargets(EditorActionContext<EditorObjectReference> context)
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
