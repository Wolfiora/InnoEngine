using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests/request")]
public sealed class RequestProbeAction(
    SceneEdits edits,
    SceneQueries queries,
    IEditorActions actions
) : EditorAction<GameObject, string>
{
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, string> context)
        => context.targets.All(target => target is GameObject gameObject
                                         && queries.FindHierarchyTarget(EditorObjectReference.Capture(gameObject)) is { isEditable: true })
           && actions.Describe("tests/request").Count == 1
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Request probe targets must be editable objects with one declaration.");

    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Rename explicit targets");
        foreach (GameObject target in context.targets.Cast<GameObject>())
        {
            EditorObjectReference reference = EditorObjectReference.Capture(target);
            if (queries.FindHierarchyTarget(reference) is not { } snapshot)
            {
                return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The requested object has retired.");
            }
            SceneEditResult result = edits.RenameGameObjectAsync(snapshot, context.argument, context.cancellationToken).Result;
            if (!result.succeeded)
            {
                return EditorActionResult.Failure(EditorActionStatus.Failed, result.message ?? "The rename failed.");
            }
        }
        transaction.Commit();
        return EditorActionResult.Success(context.targets.Cast<GameObject>().Select(EditorObjectReference.Capture).ToArray());
    }
}
