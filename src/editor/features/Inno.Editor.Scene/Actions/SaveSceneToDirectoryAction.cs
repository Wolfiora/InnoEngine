using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SAVE_SCENE_TO_DIRECTORY,
    description = "Saves the target scene as a new scene asset in a project folder."
)]
internal sealed class SaveSceneToDirectoryAction(
    SceneQueries queries,
    SceneEdits edits
) : SceneEditAction<string>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, string> context)
        => Availability(edits.CheckSaveAsset(context.targets.Count == 1 ? Find(context.target) : null, SceneObjectKind.Scene));

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, string> context)
        => Find(context.target) is { } target
           ? Complete(edits.SaveSceneToDirectoryAsync(target, context.argument, context.cancellationToken), [target.reference])
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The scene document has retired.");
}
