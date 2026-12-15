using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.SET_ENABLED,
    transactional = true,
    description = "Changes the explicit activation flag of scene objects, behaviors or systems."
)]
internal sealed class SetSceneMemberEnabledAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<bool>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, bool> context)
        => FindTargets(context) is { } targets
           ? Availability(edits.CheckEnabled(targets))
           : EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "An activation target has retired.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, bool> context)
        => FindTargets(context) is { } targets
           ? Complete(
               edits.SetEnabledAsync(targets, context.argument, context.cancellationToken),
               targets.Select(static target => target.reference).ToArray()
           )
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "An activation target has retired.");

    private SceneObjectSnapshot[]? FindTargets(EditorActionContext<EditorObjectReference, bool> context)
    {
        var result = new SceneObjectSnapshot[context.targets.Count];
        for (int index = 0; index < result.Length; index++)
        {
            if (context.targets[index] is not EditorObjectReference reference || Find(reference) is not { } snapshot)
            {
                return null;
            }
            result[index] = snapshot;
        }
        return result;
    }
}
