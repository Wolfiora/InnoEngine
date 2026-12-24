using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_PROPERTY,
    transactional = true,
    description = "Assigns a serialized property value on the target scene object, component or system."
)]
internal sealed class SetScenePropertyAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<ScenePropertyAssignment>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, ScenePropertyAssignment> context)
        => context.targets.All(static target => target is EditorObjectReference)
           ? Availability(
               edits.CheckPropertyAssignments(
                   context.targets.Cast<EditorObjectReference>().ToArray(),
                   context.argument,
                   context.operationID != Guid.Empty
               )
           )
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A property target has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, ScenePropertyAssignment> context)
    {
        if (!context.targets.All(static target => target is EditorObjectReference))
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "A property target has retired.");
        }
        string? mergeKey = context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N");
        EditorObjectReference[] targets = context.targets.Cast<EditorObjectReference>().ToArray();
        return edits.PreviewProperties(context, targets, [context.argument])
               ?? Complete(edits.SetPropertyAsync(targets, context.argument, mergeKey, context.cancellationToken), targets);
    }
}
