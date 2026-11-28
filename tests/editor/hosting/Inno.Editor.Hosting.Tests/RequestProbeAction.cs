using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Hosting.Tests;

[EditorAction("tests/request")]
public sealed class RequestProbeAction(
    SceneEdits edits,
    IEditorActions actions
) : EditorAction<GameObject, string>
{
    protected override EditorActionState Query(EditorActionContext<GameObject, string> context)
        => context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           && actions.Describe("tests/request").Count == 1 ? EditorActionState.enabled : EditorActionState.disabled;

    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Rename explicit targets");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            edits.RenameGameObject(target, context.argument);
        }
        transaction.Commit();
        return EditorActionResult.Success(context.targets.Cast<GameObject>().Select(EditorObjectReference.Capture).ToArray());
    }
}
