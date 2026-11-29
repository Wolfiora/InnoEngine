using System;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_RENAME,
    transactional = true,
    description = "Renames the target scene or game object."
)]
internal sealed class RenameSceneTargetAction(SceneEdits edits) : EditorAction<EngineObject, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EngineObject, string> context)
        => !string.IsNullOrWhiteSpace(context.argument) && context.target switch
        {
            GameObject gameObject => edits.CanEdit(gameObject),
            GameScene scene => edits.CanEdit(scene),
            _ => false
        } ? EditorActionAvailability.available : EditorActionAvailability.Unavailable("The name or target is not editable.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        switch (context.target)
        {
            case GameObject gameObject:
                edits.RenameGameObject(gameObject, context.argument);
                break;
            case GameScene scene:
                edits.RenameScene(scene, context.argument);
                break;
            default:
                throw new InvalidOperationException("The target is not a scene or game object.");
        }
        return EditorActionResult.Success(EditorObjectReference.Capture(context.target));
    }
}
