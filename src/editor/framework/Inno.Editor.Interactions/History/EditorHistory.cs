using System;
using System.Collections.Generic;
using Inno.Core.Logging;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns the bounded, transactional Undo and Redo history for one editor runtime.
/// </summary>
internal sealed partial class EditorHistory : IEditorHistory, IDisposable
{
    private readonly Stack<TransactionOperation> m_transactions = [];
    private readonly EditorHistoryOptions m_options;
    private readonly EditorHistoryBlobStore m_blobStore;
    private readonly Logger m_log;
    private List<EditorHistoryOperation> m_undo = [];
    private List<EditorHistoryOperation> m_redo = [];

    private IReadOnlyDictionary<string, EditorHistoryHandler> m_handlers = new Dictionary<string, EditorHistoryHandler>(
        StringComparer.Ordinal
    );

    private EditorHistoryContext? m_context;
    private IsolationState? m_isolation;
    private IndependentChange? m_independentChange;
    private bool m_isTransitioning;
    private bool m_isFaulted;
    private string? m_faultReason;
    private bool m_isDisposed;

    /// <summary>
    /// Creates an empty history with explicit entry, resident-memory, and temporary-disk budgets.
    /// </summary>
    /// <param name="options">
    /// The validated retention and payload storage options.
    /// </param>
    /// <param name="log">
    /// The explicitly owned category logger for transition failures.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="options"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when an option contains an invalid capacity.
    /// </exception>
    internal EditorHistory(
        EditorHistoryOptions options,
        Logger log
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);
        m_log = log;
        options.Validate();
        m_options = options;
        this.capacity = options.maxEntries;
        m_blobStore = new EditorHistoryBlobStore(options.cacheDirectory);
    }

    /// <summary>
    /// Gets the maximum number of committed top-level operations retained by this history.
    /// </summary>
    public int capacity { get; }

    /// <inheritdoc/>
    public ulong revision { get; private set; }

    /// <inheritdoc/>
    public bool canRecordIndependentChange
        => !m_isDisposed && !m_isFaulted && !m_isTransitioning
           && m_transactions.Count == 0 && m_independentChange is null;

    /// <summary>
    /// Gets whether a previous operation is currently available and permits Undo.
    /// </summary>
    public bool canUndo => canRecordIndependentChange && m_undo.Count > 0 && m_undo[^1].canUndo;

    /// <summary>
    /// Gets whether a reverted operation is currently available and permits Redo.
    /// </summary>
    public bool canRedo => canRecordIndependentChange && m_redo.Count > 0 && m_redo[^1].canRedo;

    /// <summary>
    /// Gets whether a failed compensation left the domain state indeterminate.
    /// </summary>
    public bool isFaulted => m_isFaulted;

    /// <summary>
    /// Gets the diagnostic that faulted this history, or <see langword="null"/> while the history is healthy.
    /// </summary>
    public string? faultReason => m_faultReason;

    /// <summary>
    /// Gets the next operation name displayed by the Undo command, or <see langword="null"/> when unavailable.
    /// </summary>
    public string? undoName => m_undo.Count == 0 ? null : m_undo[^1].name;

    /// <summary>
    /// Gets the next operation name displayed by the Redo command, or <see langword="null"/> when unavailable.
    /// </summary>
    public string? redoName => m_redo.Count == 0 ? null : m_redo[^1].name;

    /// <summary>
    /// Gets the diagnostic explaining why the newest Undo entry is a barrier, or <see langword="null"/> when available.
    /// </summary>
    public string? undoUnavailableReason => GetUnavailableReason(m_undo, EditorHistoryDirection.Undo);

    /// <summary>
    /// Gets the diagnostic explaining why the newest Redo entry is a barrier, or <see langword="null"/> when available.
    /// </summary>
    public string? redoUnavailableReason => GetUnavailableReason(m_redo, EditorHistoryDirection.Redo);

    /// <summary>
    /// Gets the estimated resident payload bytes retained by committed Undo and Redo entries.
    /// </summary>
    public long residentBytes
        => Sum(m_undo, static operation => operation.estimatedMemorySize)
           + Sum(m_redo, static operation => operation.estimatedMemorySize)
           + (m_isolation is IsolationState isolation
              ? Sum(
                  isolation.undo,
                  static operation => operation.estimatedMemorySize
              ) + Sum(isolation.redo, static operation => operation.estimatedMemorySize)
              : 0L);

    /// <summary>
    /// Gets the estimated temporary disk payload bytes retained by committed Undo and Redo entries.
    /// </summary>
    public long diskBytes
        => Sum(m_undo, static operation => operation.estimatedDiskSize)
           + Sum(m_redo, static operation => operation.estimatedDiskSize)
           + (m_isolation is IsolationState isolation
              ? Sum(
                  isolation.undo,
                  static operation => operation.estimatedDiskSize
              ) + Sum(isolation.redo, static operation => operation.estimatedDiskSize)
              : 0L);

    /// <inheritdoc/>
    public IDisposable ReserveIndependentChange()
    {
        EnsureMutable();
        if (m_transactions.Count != 0)
        {
            throw new InvalidOperationException("An independent history change cannot join a transaction.");
        }
        return m_independentChange = new IndependentChange(this);
    }

    /// <summary>
    /// Begins an atomic group whose child operations appear as one Undo entry.
    /// </summary>
    /// <param name="name">
    /// The user-facing name of the grouped operation.
    /// </param>
    /// <returns>
    /// A transaction that must be committed or rolled back.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="name"/> is empty.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown while Undo or Redo is executing.
    /// </exception>
    public EditorHistoryTransaction BeginTransaction(string name)
    {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Guid id = Guid.NewGuid();
        var operation = new TransactionOperation(name, id);
        m_transactions.Push(operation);
        return new EditorHistoryTransaction(this, name, id);
    }

    /// <summary>
    /// Applies a neutral change through its current-generation handler and records it only when successful.
    /// </summary>
    /// <param name="name">
    /// The user-facing operation name.
    /// </param>
    /// <param name="change">
    /// The independently owned neutral change whose ownership transfers to the history.
    /// </param>
    /// <returns>
    /// The result of applying the change in the Redo direction.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="name"/> is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="change"/> is <see langword="null"/>.
    /// </exception>
    public EditorHistoryResult Execute(
        string name,
        EditorHistoryChange change
    ) {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(change);
        DataOperation operation;
        try
        {
            operation = new DataOperation(this, name, change);
        }
        finally
        {
            change.Dispose();
        }

        EditorHistoryResult result;
        m_isTransitioning = true;
        try
        {
            result = Invoke(operation.RedoInternal, name, "execute");
        }
        finally
        {
            m_isTransitioning = false;
        }
        if (result.succeeded)
        {
            Record(operation);
        }
        else
        {
            ObserveFailure(result);
            operation.Dispose();
        }

        return result;
    }

    /// <summary>
    /// Records a neutral change whose mutation has already been applied by its feature facade.
    /// </summary>
    /// <param name="name">
    /// The user-facing operation name.
    /// </param>
    /// <param name="change">
    /// The independently owned neutral change whose ownership transfers to the history.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="name"/> is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="change"/> is <see langword="null"/>.
    /// </exception>
    public void RecordApplied(
        string name,
        EditorHistoryChange change
    ) {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            if (m_transactions.Count != 0 && TryGetHandler(change.kind, out EditorHistoryHandler? handler)
                && handler is { requiresAsyncInternal: true }
            ) {
                throw new InvalidOperationException("An asynchronous history entry cannot join a synchronous transaction.");
            }
            Record(new DataOperation(this, name, change));
        }
        finally
        {
            change.Dispose();
        }
    }

    /// <summary>
    /// Attempts to restore the state preceding the newest committed operation.
    /// </summary>
    /// <returns>
    /// The transition result. A failed operation remains available for retry.
    /// </returns>
    public EditorHistoryResult Undo() => Transition(m_undo, m_redo, undo: true);

    /// <summary>
    /// Attempts to reapply the newest reverted operation.
    /// </summary>
    /// <returns>
    /// The transition result. A failed operation remains available for retry.
    /// </returns>
    public EditorHistoryResult Redo() => Transition(m_redo, m_undo, undo: false);

    /// <summary>
    /// Clears this history and releases every retained operation.
    /// </summary>
    public void Dispose()
    {
        if (m_isDisposed)
        {
            return;
        }
        RetirePendingTransition();
        Clear();
        m_handlers = new Dictionary<string, EditorHistoryHandler>(StringComparer.Ordinal);
        m_blobStore.Dispose();
        m_isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal EditorHistorySnapshot Capture() => new(this, m_undo.Count, m_redo.Count, m_transactions.Count);

    /// <summary>
    /// Executes a mutation and records its inverse only when the mutation succeeds.
    /// </summary>
    /// <param name="name">
    /// The user-facing operation name.
    /// </param>
    /// <param name="execute">
    /// The callback that applies the initial mutation and every future Redo.
    /// </param>
    /// <param name="undo">
    /// The callback that restores the previous state.
    /// </param>
    /// <param name="mergeKey">
    /// An optional stable key used to coalesce adjacent value-like edits.
    /// </param>
    /// <returns>
    /// The result produced by the initial mutation.
    /// </returns>
    internal EditorHistoryResult Execute(
        string name,
        Func<EditorHistoryResult> execute,
        Func<EditorHistoryResult> undo,
        object? mergeKey = null
    ) {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(undo);
        var operation = new DelegateOperation(name, undo, execute, mergeKey);
        EditorHistoryResult result = Invoke(operation.RedoInternal, name, "execute");
        if (result.succeeded)
        {
            Record(operation);
        }
        else
        {
            ObserveFailure(result);
            operation.Dispose();
        }

        return result;
    }

    /// <summary>
    /// Records a mutation that has already been applied by the caller.
    /// </summary>
    /// <param name="operation">
    /// The complete reversible operation representing the applied state.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="operation"/> is <see langword="null"/>.
    /// </exception>
    internal void RecordApplied(EditorHistoryOperation operation)
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(operation);
        Record(operation);
    }

    /// <summary>
    /// Records an already-applied value change with automatic adjacent-edit coalescing.
    /// </summary>
    /// <typeparam name="T">
    /// The value type captured by the operation.
    /// </typeparam>
    /// <param name="name">
    /// The user-facing operation name.
    /// </param>
    /// <param name="before">
    /// The value that existed before the edit.
    /// </param>
    /// <param name="after">
    /// The value produced by the edit.
    /// </param>
    /// <param name="apply">
    /// The callback that assigns either captured value.
    /// </param>
    /// <param name="mergeKey">
    /// A stable key identifying edits to the same logical value.
    /// </param>
    internal void RecordValue<T>(
        string name,
        T before,
        T after,
        Action<T> apply,
        object mergeKey
    ) {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(mergeKey);
        Record(new ValueOperation<T>(name, before, after, apply, mergeKey));
    }

    /// <summary>
    /// Starts a temporary empty history branch while retaining the current branch for restoration.
    /// </summary>
    /// <returns>
    /// A scope that discards the temporary branch and restores the retained branch.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown during an Undo, Redo, transaction, or another isolated branch.
    /// </exception>
    internal IDisposable BeginIsolation()
    {
        EnsureMutable();
        if (m_transactions.Count != 0)
        {
            throw new InvalidOperationException("Editor history cannot be isolated during a transaction.");
        }
        if (m_isolation is not null)
        {
            throw new InvalidOperationException("Editor history already owns an isolated branch.");
        }
        ReleaseAvailability();
        var isolation = new IsolationState(m_undo, m_redo, m_isFaulted, m_faultReason);
        m_isolation = isolation;
        m_undo = [];
        m_redo = [];
        m_isFaulted = false;
        m_faultReason = null;
        return new Isolation(this, isolation);
    }

    /// <summary>
    /// Removes and disposes every Undo and Redo operation.
    /// </summary>
    internal void Clear()
    {
        if (m_isDisposed)
        {
            return;
        }
        if (m_isTransitioning)
        {
            throw new InvalidOperationException("Editor history cannot be cleared during Undo or Redo.");
        }
        ReleaseAvailability();
        DisposeAll(m_undo);
        DisposeAll(m_redo);
        if (m_isolation is IsolationState isolation)
        {
            DisposeAll(isolation.undo);
            DisposeAll(isolation.redo);
            m_isolation = null;
        }

        while (m_transactions.TryPop(out TransactionOperation? transaction))
        {
            transaction.Dispose();
        }
        m_isFaulted = false;
        m_faultReason = null;
    }

    internal void CommitTransaction(EditorHistoryTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        EnsureMutable();
        TransactionOperation operation = PopTransaction(transaction.id);
        if (operation.count == 0)
        {
            operation.Dispose();
            return;
        }

        Record(operation);
    }

    internal EditorHistoryResult RollbackTransaction(EditorHistoryTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        EnsureMutable();
        TransactionOperation operation = PeekTransaction(transaction.id);
        EditorHistoryResult result;
        m_isTransitioning = true;
        try
        {
            result = Invoke(operation.UndoInternal, operation.name, "rollback");
        }
        finally
        {
            m_isTransitioning = false;
        }
        if (result.succeeded)
        {
            _ = PopTransaction(transaction.id);
            if (operation.count != 0) revision++;
            operation.Dispose();
        }
        else
        {
            ObserveFailure(result);
        }

        return result;
    }

    internal void Attach(
        EditorContext editor,
        EditorInteractions interactions
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        m_context = new EditorHistoryContext(editor, interactions);
    }

    internal HandlerUpdate PrepareHandlerUpdate(IReadOnlyDictionary<string, EditorHistoryHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        if (m_isTransitioning)
        {
            throw new InvalidOperationException("History handlers cannot change during a history transition.");
        }
        return new HandlerUpdate(this, m_handlers, handlers);
    }

    private void Record(EditorHistoryOperation operation)
    {
        revision++;
        if (m_transactions.TryPeek(out TransactionOperation? transaction))
        {
            transaction.Add(operation);
            return;
        }

        ReleaseAvailability();
        DisposeAll(m_redo);
        if (m_undo.Count > 0 && m_undo[^1].TryMergeInternal(operation))
        {
            operation.Dispose();
            return;
        }

        m_undo.Add(operation);
        int retainedUndoCount = m_isolation?.undo.Count ?? 0;
        while (m_undo.Count > 0 && m_undo.Count + retainedUndoCount > capacity)
        {
            m_undo[0].Dispose();
            m_undo.RemoveAt(0);
        }

        EnforceBudgets();
    }

    private static void DiscardRuntimeBoundEntries(
        List<EditorHistoryOperation> undo,
        List<EditorHistoryOperation> redo
    ) {
        int newestUnsafe = undo.FindLastIndex(static operation => !operation.isReloadSafe);
        if (newestUnsafe >= 0)
        {
            for (int i = newestUnsafe; i >= 0; i--)
            {
                undo[i].Dispose();
            }
            undo.RemoveRange(0, newestUnsafe + 1);
        }

        if (redo.Exists(static operation => !operation.isReloadSafe))
        {
            DisposeAll(redo);
        }
    }

    private static long Sum(
        IReadOnlyList<EditorHistoryOperation> operations,
        Func<EditorHistoryOperation, long> selector
    ) {
        long total = 0L;
        for (int i = 0; i < operations.Count; i++)
        {
            total = checked(total + selector(operations[i]));
        }
        return total;
    }

    private static void DisposeAll(List<EditorHistoryOperation> operations)
    {
        for (int i = operations.Count - 1; i >= 0; i--)
        {
            operations[i].Dispose();
        }
        operations.Clear();
    }
}
