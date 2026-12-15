using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_OBJECT_LAYER,
    transactional = true,
    description = "Assigns a layer to the target game objects."
)]
internal sealed class SetGameObjectLayerAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<int>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is { } targets
           ? Availability(edits.CheckGameObjectLayers(targets, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A layer target has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, int> context)
        => FindTargets(context.targets) is { } targets
           ? Complete(edits.SetGameObjectLayersAsync(targets, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A layer target has retired.");
}
