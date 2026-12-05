using System;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_PROPERTIES,
    transactional = true,
    description = "Applies ordered property assignments to every target as one History entry; "
                  + "an earlier assignment can reveal a conditional property, and any failure leaves every target unchanged."
)]
internal sealed class SetScenePropertiesAction(SceneEdits edits) : EditorAction<EngineObject, ScenePropertyAssignments>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EngineObject, ScenePropertyAssignments> context)
    {
        if (context.targets.Count == 0
            || context.targets.Any(target => target is not EngineObject engineObject || !edits.CanEdit(engineObject))
        ) {
            return EditorActionAvailability.Unavailable("Every target must be an editable scene object.");
        }
        ScenePropertyAssignment[]? assignments = context.argument.assignments;
        return assignments is null || assignments.Length is 0 or > ScenePropertyAssignments.C_MAX_ASSIGNMENTS
               || assignments.Any(static assignment => string.IsNullOrWhiteSpace(assignment.property))
               ? EditorActionAvailability.Unavailable(
                   $"Between 1 and {ScenePropertyAssignments.C_MAX_ASSIGNMENTS} named property assignments are required."
               )
               : EditorActionAvailability.available;
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject, ScenePropertyAssignments> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        string? mergeKey = context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N");
        EngineObject[] targets = context.targets.Cast<EngineObject>().ToArray();
        edits.ApplyPropertyAssignmentSet(targets, context.argument.assignments, mergeKey, context.cancellationToken);
        return EditorActionResult.Success(targets.Select(EditorObjectReference.Capture).ToArray());
    }
}
