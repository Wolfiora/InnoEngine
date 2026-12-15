using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.ADD_SYSTEM,
    transactional = true,
    description = "Adds a game system of the requested type to the target scene."
)]
internal sealed class AddSystemAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<TypeRef>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, TypeRef> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot scene]
           ? Availability(edits.CheckAddElements([scene], SceneObjectKind.System, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose one current scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, TypeRef> context)
        => FindTargets(context.targets) is [SceneObjectSnapshot scene]
           ? Complete(edits.AddSystemAsync(scene, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose one current scene.");
}
