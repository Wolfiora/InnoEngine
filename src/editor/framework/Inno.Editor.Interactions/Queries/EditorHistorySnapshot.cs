namespace Inno.Editor.Interactions;

/// <summary>
/// Captures history availability and entry counts without retaining operations, handlers or payloads.
/// </summary>
public sealed class EditorHistorySnapshot
{
    internal EditorHistorySnapshot(
        IEditorHistory history,
        int undoCount,
        int redoCount,
        int transactionDepth
    ) {
        this.undoCount = undoCount;
        this.redoCount = redoCount;
        this.transactionDepth = transactionDepth;
        this.residentBytes = history.residentBytes;
        this.diskBytes = history.diskBytes;
        this.canUndo = history.canUndo;
        this.canRedo = history.canRedo;
        this.undoName = history.undoName;
        this.redoName = history.redoName;
        this.undoUnavailableReason = history.undoUnavailableReason;
        this.redoUnavailableReason = history.redoUnavailableReason;
        this.isFaulted = history.isFaulted;
        this.faultReason = history.faultReason;
    }

    /// <summary>
    /// Gets the number of committed top-level Undo entries.
    /// </summary>
    public int undoCount { get; }

    /// <summary>
    /// Gets the number of top-level Redo entries.
    /// </summary>
    public int redoCount { get; }

    /// <summary>
    /// Gets the number of currently open nested transactions.
    /// </summary>
    public int transactionDepth { get; }

    /// <summary>
    /// Gets the history storage retained in memory at capture time, in bytes.
    /// </summary>
    public long residentBytes { get; }

    /// <summary>
    /// Gets the history storage retained on disk at capture time, in bytes.
    /// </summary>
    public long diskBytes { get; }

    /// <summary>
    /// Gets whether Undo was available at capture time.
    /// </summary>
    public bool canUndo { get; }

    /// <summary>
    /// Gets whether Redo was available at capture time.
    /// </summary>
    public bool canRedo { get; }

    /// <summary>
    /// Gets the next Undo label, or null when empty.
    /// </summary>
    public string? undoName { get; }

    /// <summary>
    /// Gets the next Redo label, or null when empty.
    /// </summary>
    public string? redoName { get; }

    /// <summary>
    /// Gets the captured Undo rejection reason.
    /// </summary>
    public string? undoUnavailableReason { get; }

    /// <summary>
    /// Gets the captured Redo rejection reason.
    /// </summary>
    public string? redoUnavailableReason { get; }

    /// <summary>
    /// Gets whether a failed compensation has faulted the history.
    /// </summary>
    public bool isFaulted { get; }

    /// <summary>
    /// Gets the captured fault explanation without retaining an exception.
    /// </summary>
    public string? faultReason { get; }
}
