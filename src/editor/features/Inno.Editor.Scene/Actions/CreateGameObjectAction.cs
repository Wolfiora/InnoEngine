using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.CREATE_GAME_OBJECT,
    transactional = true,
    description = "Creates an empty root in the targeted scene or a child under the targeted object."
)]
internal sealed class CreateGameObjectAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => FindDestination(context) is { } target
           ? m_outcome.Availability(edits.CheckCreateGameObject(target))
           : EditorActionAvailability.Refused(EditorActionStatus.Rejected, "Choose one scene or parent object.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<EditorObjectReference> context)
        => FindDestination(context) is not null ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => FindDestination(context) is { } target
           ? m_outcome.Complete(edits.CreateGameObjectAsync(target, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.Rejected, "Choose one scene or parent object.");

    private SceneObjectSnapshot? FindDestination(EditorActionContext<EditorObjectReference> context)
        => context.targets.Count == 1 && queries.FindHierarchyTarget(context.target) is
           { kind: SceneObjectKind.Scene or SceneObjectKind.Object } destination
           ? destination
           : null;
}
