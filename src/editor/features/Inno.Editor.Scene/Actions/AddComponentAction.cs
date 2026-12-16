using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.ADD_COMPONENT,
    transactional = true,
    description = "Adds a component of the requested type to the target game objects."
)]
internal sealed class AddComponentAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<TypeRef>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, TypeRef> context)
        => FindTargets(context.targets) is { } targets
           ? Availability(edits.CheckAddElements(targets, SceneObjectKind.Component, context.argument))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A component owner has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, TypeRef> context)
        => FindTargets(context.targets) is { } targets
           ? Complete(edits.AddElementsAsync(targets, SceneObjectKind.Component, context.argument, context.cancellationToken))
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A component owner has retired.");
}
