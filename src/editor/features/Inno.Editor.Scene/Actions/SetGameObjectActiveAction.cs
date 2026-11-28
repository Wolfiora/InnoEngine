using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.C_SET_OBJECT_ACTIVE, transactional = true)]
internal sealed class SetGameObjectActiveAction(SceneEdits edits) : EditorAction<GameObject, bool>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<GameObject, bool> context)
        => context.targets.Count > 0
           && context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           ? EditorActionState.enabled
           : EditorActionState.disabled;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, bool> context)
    {
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Set Selected Active");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            edits.SetGameObjectActive(target, context.argument);
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
