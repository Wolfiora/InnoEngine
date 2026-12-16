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
    public SceneEditAvailability Query(SceneEditBatch batch) => new(PrepareBatch(batch));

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
        return SubmitAsync(batch.operation, cancellationToken);
    }

    private ValueTask<SceneEditResult> SubmitAsync(
        SceneEditBatch.Operation? operation,
        CancellationToken cancellationToken
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (operation is SceneEditBatch.Creation create)
        {
            SceneEditResult? failure = PrepareCreation(create, out ScriptExecutionSceneObjectCreation creation);
            return failure is null
                   ? CreateGameObjectCoreAsync(create.destination, creation, cancellationToken)
                   : ValueTask.FromResult(failure);
        }
        if (operation is SceneEditBatch.Move move)
        {
            SceneEditResult? failure = PrepareMove(move.targets, move.destination, move.placement, move.index, out HierarchyMove? plan);
            return failure is null
                   ? ApplyMoveAsync(move.targets, move.destination, plan!, cancellationToken)
                   : ValueTask.FromResult(failure);
        }
        return operation switch
        {
            SceneEditBatch.Deletion deletion => ApplyDeletionAsync(deletion.targets, cancellationToken),
            SceneEditBatch.Duplication duplication => ApplyDuplicationAsync(duplication.targets, cancellationToken),
            SceneEditBatch.Properties properties => ApplyPropertiesAsync(
                properties.targets,
                properties.assignments,
                properties.mergeKey,
                cancellationToken
            ),
            SceneEditBatch.Activation activation => ApplyActivationAsync(activation.targets, activation.enabled, cancellationToken),
            SceneEditBatch.Addition addition => ApplyAdditionAsync(
                addition.targets,
                addition.kind,
                new TypeRef(addition.typeID),
                cancellationToken
            ),
            SceneEditBatch.Removal removal => ApplyRemovalAsync(removal.targets, removal.kind, cancellationToken),
            SceneEditBatch.Reset reset => ApplyResetAsync(reset.targets, reset.kind),
            SceneEditBatch.Reorder reorder => ApplyReorderAsync(reorder.target, reorder.kind, reorder.index),
            SceneEditBatch.Metadata metadata => ApplyMetadataAsync(metadata.assignments, metadata.historyName, cancellationToken),
            SceneEditBatch.SingleProperty single => ApplySinglePropertyAsync(
                single.targets,
                single.assignment,
                single.mergeKey,
                cancellationToken
            ),
            SceneEditBatch.TransformChange change => ApplyTransformChangeAsync(
                change.target,
                change.assignment,
                change.operationID,
                cancellationToken
            ),
            SceneEditBatch.AnimationParameter animation => ApplyAnimationParameterAsync(
                animation.reference,
                animation.change,
                cancellationToken
            ),
            SceneEditBatch.ComponentCopy copy => ApplyComponentCopyAsync(copy.source, copy.destinations),
            _ => ValueTask.FromResult(InvalidOperation())
        };
    }

    private SceneEditResult? PrepareBatch(SceneEditBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return batch.operation switch
        {
            SceneEditBatch.Creation create => PrepareCreation(create, out _),
            SceneEditBatch.Move move => PrepareMove(move.targets, move.destination, move.placement, move.index, out _),
            SceneEditBatch.Metadata metadata => CheckMetadata(metadata.assignments),
            SceneEditBatch.Properties properties => CheckPropertyAssignmentSet(properties.targets, properties.assignments),
            SceneEditBatch.Activation activation => CheckEnabled(activation.targets),
            SceneEditBatch.Deletion deletion => CheckDeleteGameObjects(deletion.targets),
            SceneEditBatch.Duplication duplication => CheckDuplicate(duplication.targets),
            SceneEditBatch.Addition add => CheckAddElements(add.targets, add.kind, new TypeRef(add.typeID)),
            SceneEditBatch.Removal removal => CheckRemoveElements(removal.targets, removal.kind),
            SceneEditBatch.Reset reset => CheckResetElements(reset.targets, reset.kind),
            SceneEditBatch.Reorder order => CheckIndex(order.target, order.kind, order.index),
            SceneEditBatch.TransformChange change => CheckTransform(change.target, change.assignment),
            _ => InvalidOperation()
        };
    }

    private SceneEditResult? PrepareCreation(
        SceneEditBatch.Creation create,
        out ScriptExecutionSceneObjectCreation creation
    ) {
        SceneObjectDraft draft = create.draft;
        Vector3 position = draft.localPosition;
        creation = new ScriptExecutionSceneObjectCreation(
            draft.name,
            position.x,
            position.y,
            position.z,
            draft.tag?.Trim() ?? string.Empty,
            draft.layer.index
        );
        return creation.isValid
               ? CheckCreationDestination(create.destination)
               : new SceneEditResult(SceneEditStatus.Rejected, "Use a nonblank, bounded name and tag and a finite local position.");
    }

    private static SceneEditResult InvalidOperation()
        => new(SceneEditStatus.Rejected, "Choose one operation supported by the captured target.");
}
