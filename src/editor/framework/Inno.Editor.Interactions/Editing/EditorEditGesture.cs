using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns a continuous presentation gesture through the same client protocol used by external action callers.
/// </summary>
/// <remarks>
/// Use on the workspace owner thread. Every update is an ordinary action in one reversible edit.
/// Retired generations invalidate the operation; disposal releases the client after pending rollback succeeds.
/// </remarks>
public sealed class EditorEditGesture : IDisposable
{
    private readonly Guid m_operation;
    private EditorActionClient? m_client;

    /// <summary>
    /// Begins a client-owned gesture in the shared action workspace.
    /// </summary>
    /// <param name="actions">
    /// The authoritative action owner, which must outlive the gesture's editing work.
    /// </param>
    /// <param name="name">
    /// The single history entry name published on successful commit.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Another client owns an edit, or the workspace cannot begin a reversible operation.
    /// </exception>
    public EditorEditGesture(
        IEditorActions actions,
        string name
    ) {
        ArgumentNullException.ThrowIfNull(actions);
        EditorActionClient client = actions.CreateClient();
        EditorActionResult result;
        try
        {
            result = client.BeginEdit(name, allowPreview: true);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        if (!result.accepted)
        {
            client.Dispose();
            throw new InvalidOperationException(result.message);
        }
        m_client = client;
        m_operation = result.operationID;
        this.mergeKey = "gesture:" + m_operation.ToString("N");
    }

    /// <summary>
    /// Gets the unique merge boundary for updates within this gesture.
    /// </summary>
    public string mergeKey { get; }

    /// <summary>
    /// Gets whether the current generation still owns this unfinished operation, including a blocked rollback.
    /// </summary>
    public bool isActive => m_client?.GetOperation(m_operation).status == EditorActionStatus.Running;

    /// <summary>
    /// Applies one declared transactional action through the shared router.
    /// </summary>
    /// <param name="request">
    /// Explicit targets and copied parameters for the current workspace.
    /// </param>
    /// <returns>
    /// The child outcome. Failure rolls back the entire gesture through the client protocol.
    /// </returns>
    public EditorActionResult Execute(EditorActionRequest request) => RequireClient().Update(m_operation, request);

    /// <summary>
    /// Publishes the edit as one history entry and releases its client.
    /// </summary>
    /// <returns>
    /// The committed result, including an asynchronous receipt for a deferred owner.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The gesture has ended, retired, or cannot currently commit; a blocked operation retains ownership.
    /// </exception>
    public EditorActionResult Commit()
    {
        EditorActionClient client = RequireClient();
        EditorActionResult result = client.Commit(m_operation);
        if (!result.accepted)
        {
            throw new InvalidOperationException(result.message);
        }
        client.Dispose();
        m_client = null;
        return result;
    }

    /// <summary>
    /// Restores the state preceding this gesture; a blocked rollback keeps the same client available for retry.
    /// </summary>
    /// <returns>
    /// The rollback outcome, including an explicit unavailable result for an already retired operation.
    /// </returns>
    public EditorActionResult Cancel()
    {
        EditorActionClient client = RequireClient();
        EditorActionResult result = client.Cancel(m_operation);
        if (result.succeeded)
        {
            client.Dispose();
            m_client = null;
        }
        return result;
    }

    /// <summary>
    /// Releases the client, rolling back unfinished work before surrendering ownership.
    /// </summary>
    /// <remarks>
    /// A retirement barrier retains the client for retry. Repeated successful disposal is harmless.
    /// </remarks>
    public void Dispose()
    {
        m_client?.Dispose();
        m_client = null;
        GC.SuppressFinalize(this);
    }

    private EditorActionClient RequireClient()
        => m_client ?? throw new InvalidOperationException("The editor gesture has already completed.");
}
