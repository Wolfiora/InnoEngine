using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Interprets neutral editor history payloads for one current-generation feature protocol.
/// </summary>
public abstract class EditorHistoryHandler
{
    /// <summary>
    /// Validates the payload protocol against this handler generation before any batch step runs.
    /// </summary>
    /// <param name="change">
    /// Borrowed neutral data. Read and validate it without retaining it or requiring its target to exist.
    /// </param>
    /// <remarks>
    /// Runs synchronously on the history owner thread. Throw when data or its protocol is unavailable.
    /// Do not mutate domain state or allocate persistent resources. Earlier batch steps may create targets.
    /// Object existence and current editability belong to Query immediately before each step.
    /// </remarks>
    protected abstract void Validate(EditorHistoryChange change);

    /// <summary>
    /// Determines whether a neutral change can currently transition in the requested direction.
    /// </summary>
    /// <param name="context">
    /// The current-generation editor services.
    /// </param>
    /// <param name="change">
    /// The neutral history change.
    /// </param>
    /// <param name="direction">
    /// The requested Undo or Redo direction.
    /// </param>
    /// <returns>
    /// The current transition availability.
    /// </returns>
    protected abstract EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    );

    /// <summary>
    /// Atomically applies a neutral history change in the requested direction.
    /// </summary>
    /// <param name="context">
    /// The current-generation editor services.
    /// </param>
    /// <param name="change">
    /// The neutral history change.
    /// </param>
    /// <param name="direction">
    /// The requested Undo or Redo direction.
    /// </param>
    /// <returns>
    /// The transition result. A failure must leave the feature in its original state.
    /// </returns>
    protected abstract EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    );

    /// <summary>
    /// Attempts to merge two adjacent changes to the same logical value.
    /// </summary>
    /// <param name="older">
    /// The existing older history change.
    /// </param>
    /// <param name="newer">
    /// The newly recorded adjacent history change.
    /// </param>
    /// <param name="merged">
    /// The independently owned merged change when successful.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when <paramref name="merged"/> replaces both input changes.
    /// </returns>
    protected virtual bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) {
        merged = null;
        return false;
    }

    /// <summary>
    /// Creates a failed result for a transition whose compensation also failed.
    /// </summary>
    /// <param name="message">
    /// The diagnostic containing both the transition and compensation failures.
    /// </param>
    /// <returns>
    /// A failure that faults the owning history.
    /// </returns>
    protected EditorHistoryResult StateIntegrityFailure(string message) => new EditorHistoryResult(message, statePreserved: false);

    internal void ValidateInternal(EditorHistoryChange change) => Validate(change);

    internal EditorHistoryAvailability QueryInternal(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => Query(context, change, direction);

    internal EditorHistoryResult ApplyInternal(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) => Apply(context, change, direction);

    internal bool TryMergeInternal(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) => TryMerge(older, newer, out merged);
}
