using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorHistory
{
    private sealed class DelegateOperation : EditorHistoryOperation
    {
        private readonly Func<EditorHistoryResult> m_undo;
        private readonly object? m_mergeKey;
        private Func<EditorHistoryResult> m_redo;

        internal DelegateOperation(
            string operationName,
            Func<EditorHistoryResult> undo,
            Func<EditorHistoryResult> redo,
            object? mergeKey
        ) {
            this.name = operationName;
            m_undo = undo;
            m_redo = redo;
            m_mergeKey = mergeKey;
        }

        /// <summary>
        /// Gets the human-readable name used for presentation and diagnostics.
        /// </summary>
        public override string name { get; }

        /// <summary>
        /// Restores the state that preceded this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Undo() => m_undo();

        /// <summary>
        /// Reapplies the state represented by this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Redo() => m_redo();

        /// <summary>
        /// Attempts to merge without changing state when the operation cannot complete.
        /// </summary>
        /// <param name="newer">
        /// The later history payload considered for coalescing.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        protected override bool TryMerge(EditorHistoryOperation newer)
        {
            if (m_mergeKey is null || newer is not DelegateOperation candidate || !Equals(m_mergeKey, candidate.m_mergeKey))
            {
                return false;
            }

            m_redo = candidate.m_redo;
            return true;
        }
    }

    private sealed class DataOperation : EditorHistoryOperation
    {
        private readonly EditorHistory m_owner;
        private readonly string m_name;
        private EditorHistoryChange m_change;

        internal DataOperation(
            EditorHistory owner,
            string operationName,
            EditorHistoryChange change
        ) {
            m_owner = owner;
            m_name = operationName;
            m_change = owner.RetainChange(change);
        }

        /// <summary>
        /// Gets the human-readable name used for presentation and diagnostics.
        /// </summary>
        public override string name => m_name;

        /// <summary>
        /// Gets whether this value can undo.
        /// </summary>
        public override bool canUndo => m_owner.Query(m_change, EditorHistoryDirection.Undo).isAvailable;

        /// <summary>
        /// Gets whether this value can redo.
        /// </summary>
        public override bool canRedo => m_owner.Query(m_change, EditorHistoryDirection.Redo).isAvailable;

        /// <summary>
        /// Gets whether this value is reload safe.
        /// </summary>
        public override bool isReloadSafe => true;

        /// <summary>
        /// Gets the estimated resident-memory cost in bytes.
        /// </summary>
        public override long estimatedMemorySize => m_change.residentSize;

        /// <summary>
        /// Gets the estimated spill-file cost in bytes.
        /// </summary>
        public override long estimatedDiskSize => m_change.diskSize;

        /// <summary>
        /// Restores the state that preceded this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Undo() => m_owner.Apply(m_change, EditorHistoryDirection.Undo);

        /// <summary>
        /// Reapplies the state represented by this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Redo() => m_owner.Apply(m_change, EditorHistoryDirection.Redo);

        internal ValueTask<EditorHistoryResult>? StartAsync(EditorHistoryDirection direction)
        {
            EditorHistoryAvailability availability = m_owner.Query(m_change, direction);
            if (!availability.isAvailable)
            {
                return ValueTask.FromResult(EditorHistoryResult.Failure(availability.message));
            }
            EditorHistoryHandler handler = m_owner.m_handlers[m_change.kind];
            return handler.requiresAsyncInternal
                   ? handler.ApplyAsyncInternal(m_owner.m_context!, m_change, direction)
                   : null;
        }

        internal IDisposable? ObserveAvailability()
        {
            if (!m_owner.ValidateProtocol(m_change).isAvailable)
            {
                return null;
            }
            return m_owner.m_handlers[m_change.kind].ObserveAvailabilityInternal(m_change);
        }

        /// <summary>
        /// Attempts to merge without changing state when the operation cannot complete.
        /// </summary>
        /// <param name="newer">
        /// The later history payload considered for coalescing.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        protected override bool TryMerge(EditorHistoryOperation newer)
        {
            if (newer is not DataOperation candidate
                || !m_owner.TryMerge(m_change, candidate.m_change, out EditorHistoryChange? merged)
                || merged is null
            ) {
                return false;
            }

            EditorHistoryChange retained;
            try
            {
                retained = m_owner.RetainChange(merged);
            }
            finally
            {
                merged.Dispose();
            }

            m_change.Dispose();
            m_change = retained;
            return true;
        }

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        /// <param name="disposing">
        /// Whether the owner is permanently disposing rather than clearing reusable state.
        /// </param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                m_change.Dispose();
            }
        }

        internal override EditorHistoryAvailability ValidateProtocol() => m_owner.ValidateProtocol(m_change);

        internal override EditorHistoryAvailability QueryAvailability(EditorHistoryDirection direction)
            => m_owner.Query(m_change, direction);
    }

    private sealed class ValueOperation<T> : EditorHistoryOperation
    {
        private const double MERGE_WINDOW_SECONDS = 1.0;
        private readonly T m_before;
        private readonly Action<T> m_apply;
        private readonly object m_mergeKey;
        private T m_after;
        private long m_lastEditTimestamp;

        internal ValueOperation(
            string operationName,
            T before,
            T after,
            Action<T> apply,
            object mergeKey
        ) {
            this.name = operationName;
            m_before = before;
            m_after = after;
            m_apply = apply;
            m_mergeKey = mergeKey;
            m_lastEditTimestamp = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Gets the human-readable name used for presentation and diagnostics.
        /// </summary>
        public override string name { get; }

        /// <summary>
        /// Restores the state that preceded this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Undo()
        {
            m_apply(m_before);
            return EditorHistoryResult.Success();
        }

        /// <summary>
        /// Reapplies the state represented by this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Redo()
        {
            m_apply(m_after);
            return EditorHistoryResult.Success();
        }

        /// <summary>
        /// Attempts to merge without changing state when the operation cannot complete.
        /// </summary>
        /// <param name="newer">
        /// The later history payload considered for coalescing.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
        /// </returns>
        protected override bool TryMerge(EditorHistoryOperation newer)
        {
            if (newer is not ValueOperation<T> candidate
                || !Equals(m_mergeKey, candidate.m_mergeKey)
                || Stopwatch.GetElapsedTime(
                    m_lastEditTimestamp,
                    candidate.m_lastEditTimestamp
                ).TotalSeconds > MERGE_WINDOW_SECONDS
            ) {
                return false;
            }
            m_after = candidate.m_after;
            m_lastEditTimestamp = candidate.m_lastEditTimestamp;
            return true;
        }
    }

    private sealed class TransactionOperation(
        string operationName,
        Guid transactionID
    ) : EditorHistoryOperation
    {
        private readonly List<EditorHistoryOperation> m_children = [];

        /// <summary>
        /// Gets the human-readable name used for presentation and diagnostics.
        /// </summary>
        public override string name => operationName;

        /// <summary>
        /// Gets whether this value is reload safe.
        /// </summary>
        public override bool isReloadSafe => m_children.TrueForAll(static operation => operation.isReloadSafe);

        /// <summary>
        /// Gets whether this value can undo.
        /// </summary>
        public override bool canUndo => QueryAvailability(EditorHistoryDirection.Undo).isAvailable;

        /// <summary>
        /// Gets whether this value can redo.
        /// </summary>
        public override bool canRedo => QueryAvailability(EditorHistoryDirection.Redo).isAvailable;

        /// <summary>
        /// Gets the estimated resident-memory cost in bytes.
        /// </summary>
        public override long estimatedMemorySize => Sum(m_children, static operation => operation.estimatedMemorySize);

        /// <summary>
        /// Gets the estimated spill-file cost in bytes.
        /// </summary>
        public override long estimatedDiskSize => Sum(m_children, static operation => operation.estimatedDiskSize);

        internal Guid id => transactionID;
        internal int count => m_children.Count;

        /// <summary>
        /// Restores the state that preceded this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Undo()
        {
            List<string> compensationFailures = [];
            for (int i = m_children.Count - 1; i >= 0; i--)
            {
                EditorHistoryResult result = InvokeChild(m_children[i].UndoInternal, m_children[i].name, "undo");
                if (result.succeeded)
                {
                    continue;
                }
                for (int rollback = i + 1; rollback < m_children.Count; rollback++)
                {
                    EditorHistoryResult compensation = InvokeChild(
                        m_children[rollback].RedoInternal,
                        m_children[rollback].name,
                        "redo compensation"
                    );
                    if (!compensation.succeeded)
                    {
                        compensationFailures.Add($"'{m_children[rollback].name}': {compensation.message}");
                    }
                }

                return CombineFailure(result, compensationFailures, "undo");
            }

            return EditorHistoryResult.Success();
        }

        /// <summary>
        /// Reapplies the state represented by this history operation.
        /// </summary>
        /// <returns>
        /// The validated editor history result that represents the completed operation.
        /// </returns>
        protected override EditorHistoryResult Redo()
        {
            List<string> compensationFailures = [];
            for (int i = 0; i < m_children.Count; i++)
            {
                EditorHistoryResult result = InvokeChild(m_children[i].RedoInternal, m_children[i].name, "redo");
                if (result.succeeded)
                {
                    continue;
                }
                for (int rollback = i - 1; rollback >= 0; rollback--)
                {
                    EditorHistoryResult compensation = InvokeChild(
                        m_children[rollback].UndoInternal,
                        m_children[rollback].name,
                        "undo compensation"
                    );
                    if (!compensation.succeeded)
                    {
                        compensationFailures.Add($"'{m_children[rollback].name}': {compensation.message}");
                    }
                }

                return CombineFailure(result, compensationFailures, "redo");
            }

            return EditorHistoryResult.Success();
        }

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        /// <param name="disposing">
        /// Whether the owner is permanently disposing rather than clearing reusable state.
        /// </param>
        protected override void Dispose(bool disposing)
        {
            if (!disposing)
            {
                return;
            }
            for (int i = m_children.Count - 1; i >= 0; i--)
            {
                m_children[i].Dispose();
            }
            m_children.Clear();
        }

        internal override EditorHistoryAvailability ValidateProtocol()
        {
            foreach (EditorHistoryOperation child in m_children)
            {
                EditorHistoryAvailability availability = child.ValidateProtocol();
                if (!availability.isAvailable)
                {
                    return availability;
                }
            }
            return EditorHistoryAvailability.Available();
        }

        internal override EditorHistoryAvailability QueryAvailability(EditorHistoryDirection direction)
        {
            EditorHistoryAvailability protocol = ValidateProtocol();
            if (!protocol.isAvailable || m_children.Count == 0)
            {
                return protocol;
            }
            EditorHistoryOperation first = direction == EditorHistoryDirection.Undo ? m_children[^1] : m_children[0];
            return first.QueryAvailability(direction);
        }

        internal void Add(EditorHistoryOperation operation)
        {
            if (m_children.Count > 0 && m_children[^1].TryMergeInternal(operation))
            {
                operation.Dispose();
                return;
            }

            m_children.Add(operation);
        }

        private static EditorHistoryResult InvokeChild(
            Func<EditorHistoryResult> callback,
            string childName,
            string transition
        ) {
            try
            {
                return callback();
            }
            catch (Exception exception)
            {
                return EditorHistoryResult.StateIntegrityLost($"Child '{childName}' threw during {transition}: {exception.Message}");
            }
        }

        private static EditorHistoryResult CombineFailure(
            EditorHistoryResult original,
            IReadOnlyList<string> compensationFailures,
            string transition
        ) {
            if (original.statePreserved && compensationFailures.Count == 0)
            {
                return original;
            }
            string compensation = compensationFailures.Count == 0 ? "The failing child could not prove that it preserved its input state." : $"Compensation failures: {string.Join(
                "; ",
                compensationFailures
            )}";
            return EditorHistoryResult.StateIntegrityLost($"Transaction {transition} failed: {original.message} {compensation}");
        }
    }
}
