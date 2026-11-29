using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_OBJECT_ACTIVE,
    transactional = true,
    description = "Activates or deactivates the target game objects."
)]
internal sealed class SetGameObjectActiveAction(SceneEdits edits) : EditorAction<GameObject, bool>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, bool> context)
        => context.targets.Count > 0
           && context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Every target must be an object in an editable scene.");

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
