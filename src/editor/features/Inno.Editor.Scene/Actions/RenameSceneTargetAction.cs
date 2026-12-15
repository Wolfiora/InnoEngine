using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.RENAME, transactional = true, description = "Renames the target scene or game object.")]
internal sealed class RenameSceneTargetAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<string>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, string> context)
        => Find(context.target) is { } target
           ? Availability(edits.CheckRename(target, target.kind, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "The rename target has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, string> context)
        => Find(context.target) is { } target
           ? Complete(
               target.kind == SceneObjectKind.Scene
               ? edits.RenameSceneAsync(target, context.argument, context.cancellationToken)
               : edits.RenameGameObjectAsync(target, context.argument, context.cancellationToken),
               [target.reference]
           )
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The rename target has retired.");
}
