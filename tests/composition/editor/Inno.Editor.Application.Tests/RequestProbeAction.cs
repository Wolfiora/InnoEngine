using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests/request")]
public sealed class RequestProbeAction(
    SceneEdits edits,
    IEditorActions actions
) : EditorAction<GameObject, string>
{
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, string> context)
        => context.targets.All(target => target is GameObject gameObject && edits.CanEdit(gameObject))
           && actions.Describe("tests/request").Count == 1
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Request probe targets must be editable objects with one declaration.");

    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Rename explicit targets");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            edits.RenameGameObject(target, context.argument);
        }
        transaction.Commit();
        return new EditorActionResult(
            context.targets.Cast<GameObject>().Select(static target => new EditorObjectReference(target)).ToArray()
        );
    }
}
