using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.UNLOAD_SCENE,
    priority: 100,
    transactional = true,
    description = "Unloads the target scene from the Editor workspace."
)]
internal sealed class UnloadSceneCommand(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Availability(edits.CheckSceneDocument(target))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot target]
           ? m_outcome.Complete(edits.CloseSceneAsync(target, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current scene.");
}
