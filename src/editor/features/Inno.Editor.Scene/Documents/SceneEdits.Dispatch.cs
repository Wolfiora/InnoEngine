using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Mathematics;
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
    /// The refusal and its diagnostic, or null when submission is currently available.
    /// </returns>
    public SceneEditResult? Query(SceneEditBatch batch) => PrepareBatch(batch, out _, out _);

    /// <summary>
    /// Revalidates and submits one hierarchy change on the Editor thread to its captured world.
    /// </summary>
    /// <param name="batch">
    /// An ordered move or a new object with its complete initial values.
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
        return move is null
               ? CreateGameObjectCoreAsync(batch.destination, creation, cancellationToken)
               : ApplyMoveAsync(batch.targets!, batch.destination, move, cancellationToken);
    }

    private SceneEditResult? PrepareBatch(
        SceneEditBatch batch,
        out ScriptExecutionSceneObjectCreation creation,
        out HierarchyMove? move
    ) {
        ArgumentNullException.ThrowIfNull(batch);
        move = null;
        creation = default;
        if (batch.operationCount != 1)
        {
            return new(SceneEditStatus.Rejected, "Submit one creation with initial values or one ordered move.");
        }
        if (batch.creation is not { } draft)
        {
            return PrepareMove(batch.targets!, batch.destination, batch.placement, batch.index, out move);
        }
        Vector3 position = draft.localPosition;
        creation = new ScriptExecutionSceneObjectCreation(draft.name, position.x, position.y, position.z);
        return creation.isValid
               ? CheckCreationDestination(batch.destination)
               : new SceneEditResult(SceneEditStatus.Rejected, "Use a nonblank, bounded name and a finite local position.");
    }
}
