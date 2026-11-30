using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Layers;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_OBJECT_LAYER,
    transactional = true,
    description = "Assigns a layer to the target game objects."
)]
internal sealed class SetGameObjectLayerAction(SceneEdits edits) : EditorAction<GameObject, int>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, int> context)
        => context.targets.Count > 0
           && context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           && (uint)context.argument < GameLayer.C_MAX_COUNT
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Every target must be an editable object and the layer must be in range.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, int> context)
    {
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Set Selection Layer");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            edits.SetGameObjectLayer(target, new GameLayer(context.argument));
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
