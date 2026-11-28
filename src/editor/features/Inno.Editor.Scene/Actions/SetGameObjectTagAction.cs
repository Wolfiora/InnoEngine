using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.C_SET_OBJECT_TAG, transactional = true)]
internal sealed class SetGameObjectTagAction(SceneEdits edits) : EditorAction<GameObject, string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<GameObject, string> context)
        => context.targets.Count > 0
           && context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           && !string.IsNullOrWhiteSpace(context.argument) ? EditorActionState.enabled : EditorActionState.disabled;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Set Selection Tag");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            edits.SetGameObjectTag(target, context.argument);
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
