using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_OBJECT_TAG,
    transactional = true,
    description = "Assigns a tag to the target game objects."
)]
internal sealed class SetGameObjectTagAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<string>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, string> context)
        => FindTargets(context.targets) is { } targets
           ? Availability(edits.CheckGameObjectTags(targets, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A tag target has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, string> context)
        => FindTargets(context.targets) is { } targets
           ? Complete(edits.SetGameObjectTagsAsync(targets, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A tag target has retired.");
}
