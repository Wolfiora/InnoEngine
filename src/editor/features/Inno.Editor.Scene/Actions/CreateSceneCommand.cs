using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.CREATE_SCENE,
    transactional = true,
    description = "Creates a new empty scene in the Editor workspace."
)]
internal sealed class CreateSceneCommand(SceneEdits edits) : EditorAction
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context) => m_outcome.Availability(edits.CheckCreateScene());

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => m_outcome.Complete(edits.CreateSceneAsync(context.cancellationToken));
}
