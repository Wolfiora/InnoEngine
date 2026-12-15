using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.MOVE_GAME_OBJECTS,
    transactional = true,
    description = "Moves the preceding targets relative to the final target."
)]
internal sealed class MoveGameObjectsAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<SceneObjectMove>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, SceneObjectMove> context)
    {
        EditorActionAvailability availability = ReadTargets(
            context,
            out SceneObjectSnapshot[] targets,
            out SceneObjectSnapshot? destination
        );
        return availability.canExecute
               ? Availability(edits.CheckMove(targets, destination!, context.argument.placement, context.argument.index))
               : availability;
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, SceneObjectMove> context)
    {
        EditorActionAvailability availability = ReadTargets(
            context,
            out SceneObjectSnapshot[] targets,
            out SceneObjectSnapshot? destination
        );
        return availability.canExecute
               ? Complete(
                   edits.MoveGameObjectsAsync(
                       targets,
                       destination!,
                       context.argument.placement,
                       context.argument.index,
                       context.cancellationToken
                   ),
                   targets.Select(static target => target.reference).ToArray()
               )
               : EditorActionResult.Failure(availability.status, availability.reason);
    }

    private EditorActionAvailability ReadTargets(
        EditorActionContext<EditorObjectReference, SceneObjectMove> context,
        out SceneObjectSnapshot[] targets,
        out SceneObjectSnapshot? destination
    ) {
        targets = [];
        destination = null;
        if (context.targets.Count < 2)
        {
            return EditorActionAvailability.Unavailable("Select objects and a destination.");
        }
        if (context.targets[^1] is not EditorObjectReference address || Find(address) is not { } current)
        {
            return EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "The move destination has retired.");
        }
        if (context.argument.expectedHierarchyRevision is ulong revision && revision != current.hierarchyRevision)
        {
            return EditorActionAvailability.Refused(
                EditorActionStatus.Conflict,
                "The destination hierarchy changed. Choose the move again."
            );
        }

        SceneMoveSource[]? expected = context.argument.expectedSources;
        if (expected is not null && expected.Length != context.targets.Count - 1)
        {
            return EditorActionAvailability.Refused(EditorActionStatus.Conflict, "The move selection changed.");
        }
        targets = new SceneObjectSnapshot[context.targets.Count - 1];
        for (int index = 0; index < targets.Length; index++)
        {
            if (context.targets[index] is not EditorObjectReference reference || Find(reference) is not { } source)
            {
                return EditorActionAvailability.Refused(EditorActionStatus.TargetUnavailable, "A move target has retired.");
            }
            if (expected is not null && (expected[index].sceneID != source.scene.persistentID
                                         || expected[index].hierarchyRevision != source.hierarchyRevision)
            ) {
                return EditorActionAvailability.Refused(
                    EditorActionStatus.Conflict,
                    "The source hierarchy changed. Choose the move again."
                );
            }
            targets[index] = source;
        }
        destination = current;
        return EditorActionAvailability.available;
    }
}
