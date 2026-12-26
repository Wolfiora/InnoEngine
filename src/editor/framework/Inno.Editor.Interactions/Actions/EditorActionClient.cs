using System;
using System.Threading;
using Inno.Core.Execution;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns one caller's access to shared actions and reversible multi-request editing operations.
/// </summary>
/// <remarks>
/// Every method runs on the workspace owner thread. Dispose on disconnect or panel retirement.
/// The existing history serializes pending edits: other clients may query snapshots, but cannot write
/// into or finish this client's transaction. Plugin replacement cancels pending edits before services retire.
/// </remarks>
public sealed class EditorActionClient : IDisposable
{
    private readonly EditorInteractions m_owner;
    private bool m_disposed;

    internal EditorActionClient(
        EditorInteractions owner,
        Guid id
    ) {
        m_owner = owner;
        this.id = id;
    }

    /// <summary>
    /// Gets this client's identity within its owning workspace.
    /// </summary>
    public Guid id { get; }

    /// <summary>
    /// Executes an ordinary action outside any pending edit through the shared router.
    /// </summary>
    /// <param name="request">
    /// The explicit targets and captured parameters.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation checked before execution and borrowed by the action.
    /// </param>
    /// <returns>
    /// The same result available to other action callers, including conflicts with pending edits.
    /// </returns>
    public EditorActionResult Execute(
        EditorActionRequest request,
        CancellationToken cancellationToken = default
    ) {
        EnsureActive();
        return m_owner.ExecuteClientAction(id, Guid.Empty, request, cancellationToken);
    }

    /// <summary>
    /// Begins a reversible editing operation using the workspace's existing history transaction.
    /// </summary>
    /// <param name="name">
    /// The single Undo entry name published on commit.
    /// </param>
    /// <param name="allowPreview">
    /// Allow a single deferred action to replace its previous preview. Leave disabled for ordered batches.
    /// </param>
    /// <returns>
    /// A Running result with operationID, or a rejection without changing history.
    /// </returns>
    public EditorActionResult BeginEdit(
        string name,
        bool allowPreview = false
    ) {
        EnsureActive();
        return m_owner.BeginClientEdit(id, name, allowPreview);
    }

    /// <summary>
    /// Applies a transactional action inside this client's pending edit.
    /// </summary>
    /// <param name="operationID">
    /// The operation returned by BeginEdit; foreign and retired identities are rejected.
    /// </param>
    /// <param name="request">
    /// A request whose resolved declaration explicitly permits transactional editing.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation triggers rollback of the pending edit, including preceding successful updates.
    /// </param>
    /// <returns>
    /// The child result. A failed child cancels the entire edit; blocked rollback retains ownership for retry.
    /// </returns>
    public EditorActionResult Update(
        Guid operationID,
        EditorActionRequest request,
        CancellationToken cancellationToken = default
    ) {
        EnsureActive();
        if (operationID == Guid.Empty)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "An update requires a pending edit identity.");
        }
        return m_owner.ExecuteClientAction(id, operationID, request, cancellationToken);
    }

    /// <summary>
    /// Publishes this client's pending edit as one Undo entry and invalidates its operation identity.
    /// </summary>
    /// <param name="operationID">
    /// The owned pending operation.
    /// </param>
    /// <returns>
    /// Success, a foreign or stale identity rejection, or a failure retaining the uncommitted edit.
    /// </returns>
    public EditorActionResult Commit(Guid operationID)
    {
        EnsureActive();
        return m_owner.CompleteClientEdit(id, operationID, commit: true);
    }

    /// <summary>
    /// Rolls back this client's pending edit without publishing an Undo entry.
    /// </summary>
    /// <param name="operationID">
    /// The owned pending operation.
    /// </param>
    /// <returns>
    /// Success after rollback, or a failure preserving ownership when rollback can be retried.
    /// </returns>
    public EditorActionResult Cancel(Guid operationID)
    {
        EnsureActive();
        return m_owner.CompleteClientEdit(id, operationID, commit: false);
    }

    /// <summary>
    /// Checks whether an operation remains pending for this client without changing it.
    /// </summary>
    /// <param name="operationID">
    /// The operation to inspect.
    /// </param>
    /// <returns>
    /// Running for this client's current edit; a completed or retired handle is unavailable.
    /// </returns>
    public EditorActionResult GetOperation(Guid operationID)
    {
        EnsureActive();
        return m_owner.GetClientEdit(id, operationID);
    }

    /// <summary>
    /// Cancels unfinished editing and retires client-owned feature activities before releasing ownership.
    /// Repeated successful disposal is harmless.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Rollback faulted history, or the call is outside the workspace owner thread.
    /// </exception>
    /// <exception cref="RetirementPendingException">
    /// An executing callback, blocked rollback or pending feature retirement retains this client for an explicit disposal retry.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_owner.ReleaseActionClient(id);
        m_disposed = true;
        GC.SuppressFinalize(this);
    }

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_disposed, this);
}
