using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.COPY_COMPONENT_VALUES,
    transactional = true,
    description = "Copies every writable serialized value of the first target component onto the remaining targets "
                  + "of the same type as one History entry."
)]
internal sealed class CopyComponentValuesAction(
    SceneEdits edits,
    SceneQueries queries
) : EditorAction<EditorObjectReference>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot source, .. var destinations]
           ? m_outcome.Availability(edits.CheckCopyComponentValues(source, destinations))
           : EditorActionAvailability.Refused(
               EditorActionStatus.TargetUnavailable,
               "Choose the current source and destination components."
           );

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference> context)
        => queries.FindActionTargets(context.targets) is [SceneObjectSnapshot source, .. var destinations]
           ? m_outcome.Complete(
               edits.CopyComponentValuesAsync(source, destinations, context.cancellationToken),
               destinations.Select(static target => target.reference).ToArray()
           )
           : EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Choose the current source and destination components.");
}
