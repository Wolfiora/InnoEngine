using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_PROPERTIES,
    transactional = true,
    description = "Applies property assignments to selected targets as one History entry. "
                  + "In Edit Mode, earlier assignments can reveal conditional properties. "
                  + "Paused Play requires editable projected properties and exact observed values. "
                  + "For mixed values, pair one assignment per target by persistent ID."
)]
internal sealed class SetScenePropertiesAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<ScenePropertyAssignments>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, ScenePropertyAssignments> context)
        => FindTargets(context.targets) is { } targets
           ? Availability(edits.CheckPropertyAssignmentSet(targets, context.argument.assignments, context.operationID != Guid.Empty))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "Choose current scene targets.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, ScenePropertyAssignments> context)
    {
        if (FindTargets(context.targets) is not { } targets)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose current scene targets.");
        }
        string? mergeKey = context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N");
        EditorObjectReference[] references = targets.Select(static target => target.reference).ToArray();
        return edits.PreviewProperties(context, references, context.argument.assignments)
               ?? Complete(
                   edits.SetPropertiesAsync(targets, context.argument.assignments, mergeKey, context.cancellationToken),
                   references
               );
    }
}
