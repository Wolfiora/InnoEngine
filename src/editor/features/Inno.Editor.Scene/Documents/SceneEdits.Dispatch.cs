using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Checks the entire batch against local projections without issuing a worker request.
    /// </summary>
    /// <param name="batch">
    /// An Editor-thread batch with an exact destination.
    /// </param>
    /// <returns>
    /// The current admission decision and any refusal diagnostic.
    /// </returns>
    public SceneEditAvailability Query(SceneEditBatch batch) => new(PrepareBatch(batch, out _, out _));

    /// <summary>
    /// Revalidates and submits one typed change on the Editor thread to its captured world.
    /// </summary>
    /// <param name="batch">
    /// The captured targets and replacement values for one operation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission. An admitted request drains to its final receipt.
    /// </param>
    /// <returns>
    /// The owner's outcome. A rejected batch creates no object or History entry.
    /// </returns>
    public ValueTask<SceneEditResult> SubmitAsync(
        SceneEditBatch batch,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(batch);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        SceneEditResult? failure = PrepareBatch(batch, out ScriptExecutionSceneObjectCreation creation, out HierarchyMove? move);
        if (failure is not null)
        {
            return ValueTask.FromResult(failure);
        }
        SceneObjectSnapshot target = batch.destination;
        return batch.operation switch
        {
            SceneEditBatch.Creation => CreateGameObjectCoreAsync(target, creation, cancellationToken),
            SceneEditBatch.Move ordered => ApplyMoveAsync(ordered.targets, target, move!, cancellationToken),
            SceneEditBatch.Metadata metadata => SetMetadataAsync([metadata.assignment], cancellationToken),
            SceneEditBatch.Properties properties => SetPropertiesAsync([target], properties.assignments, cancellationToken),
            SceneEditBatch.Activation activation => SetEnabledAsync(target, activation.enabled, cancellationToken),
            SceneEditBatch.Deletion => DeleteGameObjectsAsync([target], cancellationToken),
            SceneEditBatch.Duplication => DuplicateGameObjectsAsync([target], cancellationToken),
            SceneEditBatch.Addition add => AddElementsAsync([target], add.kind, new TypeRef(add.typeID), cancellationToken),
            SceneEditBatch.Removal => RemoveElementsAsync([target], target.kind, cancellationToken),
            SceneEditBatch.Reset => ResetElementsAsync([target], target.kind, cancellationToken),
            SceneEditBatch.Reorder order => SetIndexAsync(target, target.kind, order.index, cancellationToken),
            _ => throw new InvalidOperationException("The prepared scene operation is unavailable.")
        };
    }

    private SceneEditResult? PrepareBatch(
        SceneEditBatch batch,
        out ScriptExecutionSceneObjectCreation creation,
        out HierarchyMove? move
    ) {
        ArgumentNullException.ThrowIfNull(batch);
        move = null;
        creation = default;
        SceneObjectSnapshot target = batch.destination;
        bool element = target.kind is SceneObjectKind.Component or SceneObjectKind.System;
        switch (batch.operation)
        {
            case SceneEditBatch.Creation create:
                SceneObjectDraft draft = create.draft;
                Vector3 position = draft.localPosition;
                creation = new ScriptExecutionSceneObjectCreation(draft.name, position.x, position.y, position.z);
                return creation.isValid
                       ? CheckCreationDestination(target)
                       : new SceneEditResult(SceneEditStatus.Rejected, "Use a nonblank, bounded name and a finite local position.");
            case SceneEditBatch.Move ordered:
                return PrepareMove(ordered.targets, target, ordered.placement, ordered.index, out move);
            case SceneEditBatch.Metadata metadata:
                return CheckMetadata([metadata.assignment]);
            case SceneEditBatch.Properties properties:
                return CheckPropertyAssignmentSet([target], properties.assignments);
            case SceneEditBatch.Activation:
                return CheckEnabled([target]);
            case SceneEditBatch.Deletion:
                return CheckDeleteGameObjects([target]);
            case SceneEditBatch.Duplication:
                return CheckDuplicate([target]);
            case SceneEditBatch.Addition add:
                return CheckAddElements([target], add.kind, new TypeRef(add.typeID));
            case SceneEditBatch.Removal when element:
                return CheckRemoveElements([target], target.kind);
            case SceneEditBatch.Reset when element:
                return CheckResetElements([target], target.kind);
            case SceneEditBatch.Reorder order when element || target.kind == SceneObjectKind.Scene:
                return CheckIndex(target, target.kind, order.index);
            default:
                return new(SceneEditStatus.Rejected, "Choose one operation supported by the captured target.");
        }
    }
}
