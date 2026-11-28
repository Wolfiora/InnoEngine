using System;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.C_SET_PROPERTY, transactional = true)]
internal sealed class SetScenePropertyAction(SceneEdits edits) : EditorAction<EngineObject, ScenePropertyAssignment>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<EngineObject, ScenePropertyAssignment> context)
    {
        try
        {
            if (context.targets.Count == 0 || context.targets.Any(static target => target is not EngineObject))
            {
                return new EditorActionState(true, false, unavailableReason: "Every target must be a current scene object.");
            }
            foreach (EngineObject target in context.targets.Cast<EngineObject>())
            {
                edits.ValidatePropertyAssignment(target, context.argument);
            }
            return EditorActionState.enabled;
        }
        catch (ArgumentException exception)
        {
            return new EditorActionState(true, false, unavailableReason: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return new EditorActionState(true, false, unavailableReason: exception.Message);
        }
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject, ScenePropertyAssignment> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        string? mergeKey = context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N");
        EngineObject[] targets = context.targets.Cast<EngineObject>().ToArray();
        edits.ApplyPropertyAssignments(targets, context.argument, mergeKey, context.cancellationToken);
        return EditorActionResult.Success(targets.Select(EditorObjectReference.Capture).ToArray());
    }
}
