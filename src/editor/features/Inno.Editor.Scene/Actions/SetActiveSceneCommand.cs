using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_ACTIVE_SCENE,
    description = "Makes the target scene the active scene for new objects."
)]
internal sealed class SetActiveSceneCommand(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Availability(edits.CheckSetActiveScene(target))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current scene.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<EditorObjectReference> context)
        => queries.FindHierarchyTarget(context.target)?.kind == SceneObjectKind.Scene
           ? EditorActionPresentation.visible
           : EditorActionPresentation.hidden;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Complete(edits.SetActiveSceneAsync(target, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current scene.");
}
