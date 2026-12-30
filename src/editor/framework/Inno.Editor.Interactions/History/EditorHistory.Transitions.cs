using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Inno.Core.Logging;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorHistory
{
    private PendingTransition? m_pendingTransition;
    private AvailabilityObservation m_undoObservation;
    private AvailabilityObservation m_redoObservation;

    /// <inheritdoc/>
    public ValueTask<EditorHistoryResult> UndoAsync() => StartTransitionAsync(m_undo, m_redo, EditorHistoryDirection.Undo);

    /// <inheritdoc/>
    public ValueTask<EditorHistoryResult> RedoAsync() => StartTransitionAsync(m_redo, m_undo, EditorHistoryDirection.Redo);

    internal void PumpTransitions()
    {
        if (m_pendingTransition is not { outcome.IsCompleted: true } transition)
        {
            return;
        }
        m_pendingTransition = null;
        try
        {
            EditorHistoryResult result = Invoke(
                () => transition.outcome.GetAwaiter().GetResult(),
                transition.operation.name,
                transition.direction.ToString()
            );
            transition.completion.SetResult(FinishTransition(transition.source, transition.destination, transition.operation, result));
        }
        finally
        {
            m_isTransitioning = false;
        }
    }

    internal void PumpAvailability()
    {
        ObserveStackTop(m_undo, ref m_undoObservation);
        ObserveStackTop(m_redo, ref m_redoObservation);
    }

    private void ObserveStackTop(
        List<EditorHistoryOperation> stack,
        ref AvailabilityObservation observation
    ) {
        DataOperation? entry = m_isFaulted || stack.Count == 0 ? null : stack[^1] as DataOperation;
        if (ReferenceEquals(entry, observation.entry))
        {
            return;
        }
        ReleaseObservation(ref observation);
        try
        {
            observation = new AvailabilityObservation(entry, entry?.ObserveAvailability());
        }
        catch (Exception exception)
        {
            observation = new AvailabilityObservation(entry, null);
            m_log.Write(LogLevel.Error, "History availability observation failed: {0}", [exception]);
        }
    }

    private void ReleaseAvailability()
    {
        ReleaseObservation(ref m_undoObservation);
        ReleaseObservation(ref m_redoObservation);
    }

    private void ReleaseObservation(ref AvailabilityObservation observation)
    {
        IDisposable? lease = observation.lease;
        observation = default;
        try
        {
            lease?.Dispose();
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "History availability observation could not be released: {0}", [exception]);
        }
    }

    private ValueTask<EditorHistoryResult> StartTransitionAsync(
        List<EditorHistoryOperation> source,
        List<EditorHistoryOperation> destination,
        EditorHistoryDirection direction
    ) {
        EnsureMutable();
        if (m_transactions.Count != 0 || source.Count == 0 || source[^1] is not DataOperation operation)
        {
            return ValueTask.FromResult(Transition(source, destination, undo: direction == EditorHistoryDirection.Undo));
        }
        m_isTransitioning = true;
        try
        {
            if (operation.StartAsync(direction) is not { } outcome)
            {
                m_isTransitioning = false;
                return ValueTask.FromResult(Transition(source, destination, undo: direction == EditorHistoryDirection.Undo));
            }
            if (outcome.IsCompletedSuccessfully)
            {
                return ValueTask.FromResult(FinishTransition(source, destination, operation, outcome.Result));
            }
            var completion = new TaskCompletionSource<EditorHistoryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            m_pendingTransition = new(source, destination, operation, direction, outcome.AsTask(), completion);
            return new(completion.Task);
        }
        catch (Exception exception)
        {
            EditorHistoryResult failure = EditorHistoryResult.StateIntegrityLost(exception.Message);
            ObserveFailure(failure);
            return ValueTask.FromResult(failure);
        }
        finally
        {
            m_isTransitioning = m_pendingTransition is not null;
        }
    }

    private void RetirePendingTransition()
    {
        if (m_pendingTransition is not { } transition)
        {
            return;
        }
        m_pendingTransition = null;
        m_isTransitioning = false;
        transition.completion.SetResult(
            EditorHistoryResult.Failure("The history branch retired before the transition could be published.")
        );
        _ = transition.outcome.ContinueWith(
            static task => _ = task.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously
        );
    }

    private EditorHistoryResult Transition(
        List<EditorHistoryOperation> source,
        List<EditorHistoryOperation> destination,
        bool undo
    ) {
        EnsureMutable();
        if (m_transactions.Count != 0)
        {
            return EditorHistoryResult.Failure("Undo and Redo are unavailable while a transaction is active.");
        }
        if (source.Count == 0)
        {
            return EditorHistoryResult.Failure(undo ? "Nothing to undo." : "Nothing to redo.");
        }
        EditorHistoryOperation operation = source[^1];
        m_isTransitioning = true;
        try
        {
            EditorHistoryResult result = Invoke(
                undo ? operation.UndoInternal : operation.RedoInternal,
                operation.name,
                undo ? "undo" : "redo"
            );
            return FinishTransition(source, destination, operation, result);
        }
        finally
        {
            m_isTransitioning = false;
        }
    }

    private EditorHistoryResult FinishTransition(
        List<EditorHistoryOperation> source,
        List<EditorHistoryOperation> destination,
        EditorHistoryOperation operation,
        EditorHistoryResult result
    ) {
        if (!result.succeeded)
        {
            ObserveFailure(result);
            return result;
        }
        source.RemoveAt(source.Count - 1);
        destination.Add(operation);
        revision++;
        return result;
    }

    private TransactionOperation PopTransaction(Guid id)
    {
        TransactionOperation operation = PeekTransaction(id);
        _ = m_transactions.Pop();
        return operation;
    }

    private TransactionOperation PeekTransaction(Guid id)
    {
        if (!m_transactions.TryPeek(out TransactionOperation? operation) || operation.id != id)
        {
            throw new InvalidOperationException("Editor history transactions must complete in stack order.");
        }
        return operation;
    }

    private void EnsureMutable()
    {
        ObjectDisposedException.ThrowIf(m_isDisposed, this);
        if (m_isFaulted)
        {
            throw new InvalidOperationException($"Editor history is faulted and must be cleared before further use. {m_faultReason}");
        }

        if (m_isTransitioning)
        {
            throw new InvalidOperationException("History cannot be modified while Undo or Redo is executing.");
        }
        if (m_independentChange is not null)
        {
            throw new InvalidOperationException("An independent change is waiting for its authority.");
        }
    }

    private void ObserveFailure(EditorHistoryResult result)
    {
        if (result.succeeded || result.statePreserved)
        {
            return;
        }
        m_isFaulted = true;
        m_faultReason = result.message;
        m_log.Write(LogLevel.Error, "Editor history was faulted because state integrity was lost: {0}", [result.message]);
    }

    private EditorHistoryChange RetainChange(EditorHistoryChange change)
        => change.Retain(
            m_blobStore,
            m_options.inlinePayloadThreshold,
            !string.IsNullOrWhiteSpace(m_options.cacheDirectory)
        );

    private bool TryGetHandler(
        string kind,
        out EditorHistoryHandler? handler
    ) => m_handlers.TryGetValue(kind, out handler);

    private EditorHistoryAvailability ValidateProtocol(EditorHistoryChange change)
    {
        if (m_context is null)
        {
            return EditorHistoryAvailability.Unavailable("The editor history is not attached to an interaction runtime.");
        }
        if (!TryGetHandler(change.kind, out EditorHistoryHandler? handler) || handler is null)
        {
            return EditorHistoryAvailability.Unavailable($"Required history handler '{change.kind}' is not loaded.");
        }

        try
        {
            handler.ValidateInternal(change);
            return EditorHistoryAvailability.Available();
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable(exception.Message);
        }
    }

    private EditorHistoryAvailability Query(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        EditorHistoryAvailability protocol = ValidateProtocol(change);
        if (!protocol.isAvailable)
        {
            return protocol;
        }
        try
        {
            return m_handlers[change.kind].QueryInternal(m_context!, change, direction);
        }
        catch (Exception exception)
        {
            return EditorHistoryAvailability.Unavailable(exception.Message);
        }
    }

    private EditorHistoryResult Apply(
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        EditorHistoryAvailability availability = Query(change, direction);
        if (!availability.isAvailable)
        {
            return EditorHistoryResult.Failure(availability.message);
        }
        EditorHistoryHandler handler = m_handlers[change.kind];
        return handler.ApplyInternal(m_context!, change, direction);
    }

    private bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        merged = null;
        if (!string.Equals(older.kind, newer.kind, StringComparison.Ordinal)
            || older.mergeKey is null
            || !string.Equals(older.mergeKey, newer.mergeKey, StringComparison.Ordinal)
            || !TryGetHandler(older.kind, out EditorHistoryHandler? handler)
            || handler is null
        ) {
            return false;
        }

        return handler.TryMergeInternal(older, newer, out merged);
    }

    private void EnforceBudgets()
    {
        while (m_undo.Count > 0 && (residentBytes > m_options.maxResidentBytes || diskBytes > m_options.maxDiskBytes))
        {
            m_undo[0].Dispose();
            m_undo.RemoveAt(0);
        }
    }

    private void DiscardRuntimeBoundEntries()
    {
        if (m_transactions.Count != 0)
        {
            while (m_transactions.TryPop(out TransactionOperation? transaction))
            {
                transaction.Dispose();
            }
        }

        DiscardRuntimeBoundEntries(m_undo, m_redo);
        if (m_isolation is IsolationState isolation)
        {
            DiscardRuntimeBoundEntries(isolation.undo, isolation.redo);
        }
    }

    private void EndIsolation(IsolationState isolation)
    {
        if (m_isDisposed || !ReferenceEquals(m_isolation, isolation))
        {
            return;
        }
        RetirePendingTransition();
        ReleaseAvailability();
        m_independentChange = null;
        DisposeAll(m_undo);
        DisposeAll(m_redo);
        while (m_transactions.TryPop(out TransactionOperation? transaction))
        {
            transaction.Dispose();
        }
        m_undo = isolation.undo;
        m_redo = isolation.redo;
        m_isFaulted = isolation.isFaulted;
        m_faultReason = isolation.faultReason;
        m_isolation = null;
    }

    private string? GetUnavailableReason(
        IReadOnlyList<EditorHistoryOperation> operations,
        EditorHistoryDirection direction
    ) {
        if (operations.Count == 0)
        {
            return null;
        }
        if (m_independentChange is not null || m_isTransitioning)
        {
            return "The most recent change is awaiting its authority.";
        }
        EditorHistoryAvailability availability = operations[^1].QueryAvailability(direction);
        return availability.isAvailable ? null : availability.message;
    }

    private EditorHistoryResult Invoke(
        Func<EditorHistoryResult> callback,
        string name,
        string transition
    ) {
        try
        {
            EditorHistoryResult result = callback();
            if (!result.succeeded)
            {
                m_log.Write(LogLevel.Warn, "Editor history operation '{0}' could not {1}: {2}", [name, transition, result.message]);
            }
            return result;
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Editor history operation '{0}' failed to {1}: {2}", [name, transition, exception]);
            return EditorHistoryResult.StateIntegrityLost(
                $"The {transition} callback for '{name}' threw before it could prove rollback: {exception.Message}"
            );
        }
    }

    private readonly record struct AvailabilityObservation(
        DataOperation? entry,
        IDisposable? lease
    );

    private sealed record PendingTransition(
        List<EditorHistoryOperation> source,
        List<EditorHistoryOperation> destination,
        EditorHistoryOperation operation,
        EditorHistoryDirection direction,
        Task<EditorHistoryResult> outcome,
        TaskCompletionSource<EditorHistoryResult> completion
    );

    private sealed class IndependentChange(EditorHistory owner) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (ReferenceEquals(owner.m_independentChange, this))
            {
                owner.m_independentChange = null;
            }
        }
    }
}
