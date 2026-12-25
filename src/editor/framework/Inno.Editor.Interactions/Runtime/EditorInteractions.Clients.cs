using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private readonly HashSet<Guid> m_actionClients = [];
    private readonly HashSet<Guid> m_retiringClients = [];
    private ClientEdit? m_clientEdit;
    private Task<EditorActionResult>? m_finishingEdit;
    private Guid m_invokingClient;
    private Guid m_invokingEdit;
    private bool m_restoringClientEdit;
    private bool m_actionClientsRetiring;
    private bool m_preparingPresentationAction;

    /// <inheritdoc/>
    public EditorActionClient CreateClient()
    {
        EnsureActionOwner();
        if (m_actionClientsRetiring)
        {
            throw new InvalidOperationException("The workspace is retiring its action clients.");
        }
        Guid id = Guid.NewGuid();
        m_actionClients.Add(id);
        return new EditorActionClient(this, id);
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorOperationSnapshot> GetOperations()
    {
        EnsureActionOwner();
        return m_clientEdit is { } edit
               ? [new EditorOperationSnapshot(edit.id, edit.client, edit.transaction.name, edit.generation)]
               : [];
    }

    internal Guid currentEditID => m_clientEdit?.id == m_invokingEdit ? m_invokingEdit : Guid.Empty;

    internal bool isPreviewing => m_clientEdit?.preview is not null && currentEditID != Guid.Empty;

    internal Guid currentClientID => m_invokingClient;

    internal bool TryStagePreview(
        Guid operation,
        string key,
        out CancellationToken cancellationToken
    ) {
        cancellationToken = default;
        if (m_clientEdit is not { } pending || operation == Guid.Empty || operation != currentEditID
            || !pending.allowPreview || pending.hasChanges || pending.previewKey is { } current && current != key
        ) {
            return false;
        }
        pending.previewKey = key;
        pending.preview ??= new CancellationTokenSource();
        cancellationToken = pending.preview.Token;
        return true;
    }

    internal bool TryBindContinuousEdit(
        Guid operation,
        string key,
        Func<bool, EditorActionResult> finish
    ) {
        if (m_clientEdit is not { } pending || pending.preview is not null && pending.finish is null
            || !TryStagePreview(operation, key, out _)
        ) {
            return false;
        }
        pending.finish ??= finish;
        return true;
    }

    internal void PreparePresentationAction()
    {
        if (m_actionInvocations != 0)
        {
            return;
        }
        using ActionInvocation invocation = EnterActionScope();
        m_preparingPresentationAction = true;
        try
        {
            PrepareOperation();
        }
        finally
        {
            m_preparingPresentationAction = false;
        }
    }

    internal EditorActionResult BeginClientEdit(
        Guid client,
        string name,
        bool allowPreview
    ) {
        EnsureClient(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (m_actionInvocations != 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "An executing callback cannot begin a multi-request edit.");
        }
        using ActionInvocation invocation = EnterActionScope();
        if (m_clientEdit is not null || m_actionClientsRetiring)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The workspace already owns a pending edit or is retiring.");
        }
        PrepareOperation();
        if (m_history.Capture().transactionDepth != 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Another editing transaction must finish first.");
        }
        try
        {
            Guid id = Guid.NewGuid();
            EditorHistoryTransaction transaction = m_history.BeginTransaction(name);
            m_clientEdit = new ClientEdit(client, id, m_catalog!.extensions.generation, transaction, allowPreview);
            return EditorActionResult.PendingEdit(id);
        }
        catch (InvalidOperationException exception)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, exception.Message);
        }
    }

    internal EditorActionResult ExecuteClientAction(
        Guid client,
        Guid edit,
        EditorActionRequest request,
        CancellationToken cancellationToken
    ) {
        EnsureClient(client);
        ArgumentNullException.ThrowIfNull(request);
        if (m_actionInvocations != 0 && !(m_preparingPresentationAction && m_actionInvocations == 1))
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "A callback cannot reenter a client's editing operation.");
        }
        using ActionInvocation invocation = EnterActionScope();
        if (edit != Guid.Empty && ValidateClientEdit(client, edit) is EditorActionResult rejected)
        {
            return rejected;
        }
        Guid previousClient = m_invokingClient;
        Guid previousEdit = m_invokingEdit;
        m_invokingClient = client;
        m_invokingEdit = edit;
        try
        {
            ClientEdit? pending = edit == Guid.Empty ? null : m_clientEdit;
            EditorActionResult result = pending?.latest is { } prior
                                        && (request.action != prior.action || !request.targets.SequenceEqual(prior.targets))
                                        ? EditorActionResult.Failure(EditorActionStatus.Conflict, "The preview targets changed.")
                                        : Execute(request, cancellationToken);
            if (result.succeeded && pending is not null)
            {
                if (pending.preview is not null)
                {
                    pending.latest = request;
                }
                else
                {
                    pending.hasChanges = true;
                }
            }
            if (!result.succeeded && edit != Guid.Empty && m_clientEdit?.id == edit)
            {
                EditorActionResult rollback = CancelClientEdit();
                if (!rollback.accepted)
                {
                    return EditorActionResult.Failure(
                        EditorActionStatus.Failed,
                        $"The action failed: {result.message} Rollback did not complete: {rollback.message}"
                    );
                }
            }
            return result;
        }
        finally
        {
            m_invokingClient = previousClient;
            m_invokingEdit = previousEdit;
        }
    }

    internal EditorActionResult CompleteClientEdit(
        Guid client,
        Guid edit,
        bool commit
    ) {
        EnsureClient(client);
        if (m_actionInvocations != 0 && !(m_preparingPresentationAction && m_actionInvocations == 1))
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "An action callback cannot finish its surrounding edit.");
        }
        using ActionInvocation invocation = EnterActionScope();
        if (ValidateClientEdit(client, edit) is EditorActionResult rejected)
        {
            return rejected;
        }
        if (!commit)
        {
            return CancelClientEdit();
        }
        ClientEdit pending = m_clientEdit!;
        try
        {
            pending.transaction.Commit();
        }
        catch (InvalidOperationException exception)
        {
            return EditorActionResult.Failure(EditorActionStatus.Failed, exception.Message);
        }
        m_clientEdit = null;
        pending.EndPreview();
        if (pending.finish is { } finish)
        {
            return FinishGesture(finish(true));
        }
        // The final request is revalidated outside the empty gesture transaction so an asynchronous
        // owner can reserve history until the authoritative receipt arrives.
        if (pending.latest is not { } request)
        {
            return EditorActionResult.Success();
        }
        Guid previous = m_invokingClient;
        m_invokingClient = client;
        try
        {
            return Execute(request);
        }
        finally
        {
            m_invokingClient = previous;
        }
    }

    internal EditorActionResult GetClientEdit(
        Guid client,
        Guid edit
    ) {
        EnsureOwnerThread();
        if (!m_actionClients.Contains(client))
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The editing client has retired with its workspace.");
        }
        using ActionInvocation invocation = EnterActionScope();
        return ValidateClientEdit(client, edit) ?? EditorActionResult.PendingEdit(edit);
    }

    internal void ReleaseActionClient(Guid client)
    {
        EnsureOwnerThread();
        if (!m_actionClients.Contains(client))
        {
            return;
        }
        if (m_actionInvocations != 0 && !(m_preparingPresentationAction && m_actionInvocations == 1))
        {
            throw new RetirementPendingException("Executing action callbacks must finish before client disposal.");
        }
        m_retiringClients.Add(client);
        if (m_clientEdit?.client == client)
        {
            RequireClientEditRetirement(waitForOwner: false);
        }
        using (ActionInvocation invocation = EnterActionScope())
        {
            events.Emit(new EditorActionClientRetiringEvent(client));
        }
        m_actionClients.Remove(client);
        m_retiringClients.Remove(client);
    }

    internal EditorActionResult? CheckClientEditAdmission(EditorActionAttribute declaration)
    {
        if (m_restoringClientEdit)
        {
            return declaration.action is EditorBuiltInInteractionIDs.SELECT or EditorBuiltInInteractionIDs.CLEAR_SELECTION
                   ? null
                   : EditorActionResult.Failure(EditorActionStatus.Conflict, "An edit rollback is restoring workspace state.");
        }
        if (m_actionClientsRetiring)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The workspace is retiring its editing clients.");
        }
        if (m_clientEdit is not ClientEdit pending)
        {
            return null;
        }
        if (pending.client != m_invokingClient || pending.id != m_invokingEdit)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "A client owns an unfinished workspace edit.");
        }
        if (declaration.transactional)
        {
            return null;
        }
        return EditorActionResult.Failure(
            EditorActionStatus.Unavailable,
            "This action cannot be rolled back inside an editing operation."
        );
    }

    internal void RetireClientEdit()
    {
        EnsureOwnerThread();
        if (m_actionInvocations != 0)
        {
            throw new InvalidOperationException("Action callbacks must finish before their editing generation can retire.");
        }
        RequireClientEditRetirement();
    }

    internal void RetireActionClients()
    {
        EnsureOwnerThread();
        m_actionClientsRetiring = true;
        if (m_actionInvocations != 0)
        {
            throw new RetirementPendingException("Action callbacks must finish before their workspace can retire.");
        }
        RequireClientEditRetirement();
        foreach (Guid client in new List<Guid>(m_actionClients))
        {
            ReleaseActionClient(client);
        }
    }

    private EditorActionResult? ValidateClientEdit(
        Guid client,
        Guid edit
    ) {
        if (m_clientEdit is not ClientEdit pending || pending.id != edit || pending.generation != m_catalog!.extensions.generation)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The editing operation has completed or retired.");
        }
        return pending.client == client
               ? null
               : EditorActionResult.Failure(EditorActionStatus.Conflict, "The editing operation belongs to another client.");
    }

    private EditorActionResult CancelClientEdit()
    {
        ClientEdit pending = m_clientEdit ?? throw new InvalidOperationException("No client edit is pending.");
        m_restoringClientEdit = true;
        try
        {
            EditorHistoryResult result = pending.transaction.Rollback();
            if (result.succeeded || !result.statePreserved)
            {
                m_clientEdit = null;
                pending.EndPreview();
                if (pending.finish is { } finish)
                {
                    return FinishGesture(finish(false));
                }
            }
            return EditorActionResult.FromHistory(result);
        }
        catch (InvalidOperationException exception)
        {
            return EditorActionResult.Failure(EditorActionStatus.Failed, exception.Message);
        }
        finally
        {
            m_restoringClientEdit = false;
        }
    }

    private EditorActionResult FinishGesture(EditorActionResult result)
    {
        m_finishingEdit = result.completion;
        return result;
    }

    private void RequireClientEditRetirement(bool waitForOwner = true)
    {
        if (m_finishingEdit is { IsCompleted: false })
        {
            throw new RetirementPendingException("The scene owner is still finishing the last gesture.");
        }
        m_finishingEdit = null;
        if (m_clientEdit is null)
        {
            return;
        }
        EditorActionResult result = CancelClientEdit();
        if (waitForOwner && result.completion is { IsCompleted: false })
        {
            throw new RetirementPendingException("The owner is still restoring the last gesture.");
        }
        if (result.accepted)
        {
            return;
        }
        if (m_clientEdit is not null)
        {
            throw new RetirementPendingException($"The pending edit retains its owners until rollback succeeds: {result.message}");
        }
        throw new InvalidOperationException($"The editing operation faulted history during retirement: {result.message}");
    }

    private void EnsureClient(Guid client)
    {
        EnsureActionOwner();
        if (!m_actionClients.Contains(client) || m_retiringClients.Contains(client))
        {
            throw new ObjectDisposedException(nameof(EditorActionClient));
        }
    }

    private sealed record ClientEdit(
        Guid client,
        Guid id,
        Guid generation,
        EditorHistoryTransaction transaction,
        bool allowPreview
    ) {
        internal bool hasChanges { get; set; }
        internal Func<bool, EditorActionResult>? finish { get; set; }
        internal string? previewKey { get; set; }
        internal CancellationTokenSource? preview { get; set; }
        internal EditorActionRequest? latest { get; set; }

        internal void EndPreview()
        {
            preview?.Cancel();
            preview?.Dispose();
        }
    }
}
