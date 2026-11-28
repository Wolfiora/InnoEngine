using System;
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
            edits.ValidatePropertyAssignment(context.target, context.argument);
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
        edits.ApplyPropertyAssignment(context.target, context.argument);
        return EditorActionResult.Success(EditorObjectReference.Capture(context.target));
    }
}
