using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Owns a current-user local endpoint and dispatches queued requests only when the Editor owner pumps it.
/// </summary>
/// <remarks>
/// Transport workers handle only neutral messages. Construct, Pump and Dispose on the Editor owner thread.
/// Stop admission and retire this server before scene/query/action services. A pending retirement retains
/// ownership for a later Dispose retry; it does not permit unloading services underneath active work.
/// </remarks>
public sealed partial class EditorAutomationServer : IDisposable
{
    private readonly EditorAutomationServerOptions m_options;
    private readonly EditorInteractions m_interactions;
    private readonly EditorAutomationRequestLedger m_requests;
    private readonly CancellationTokenSource m_stopping = new();
    private readonly ConcurrentDictionary<Guid, Connection> m_connections = [];
    private readonly Channel<PendingRequest> m_pending;
    private readonly List<DeferredReply> m_deferred = [];
    private readonly Task m_listener;
    private readonly string m_manifest;
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private bool m_retiring;
    private bool m_disposed;

    /// <summary>
    /// Starts accepting same-user connections and publishes an owned discovery record.
    /// </summary>
    /// <param name="options">
    /// Explicit project, discovery directory and bounded resource budgets.
    /// </param>
    /// <param name="interactions">
    /// Borrowed active action owner; it must outlive this endpoint.
    /// </param>
    public EditorAutomationServer(
        EditorAutomationServerOptions options,
        EditorInteractions interactions
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(interactions);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.projectDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.discoveryDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.maximumConnections, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.maximumConnections, 64);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.queueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.queueCapacity, 1000);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.maximumRememberedRequests, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.responseCacheBytes, 1024);
        m_options = options;
        m_interactions = interactions;
        Guid identity = Guid.NewGuid();
        this.session = new EditorAutomationSession
        {
            sessionID = identity,
            projectDirectory = Path.GetFullPath(options.projectDirectory),
            processID = Environment.ProcessId,
            startedAt = DateTimeOffset.UtcNow,
            pipeName = EditorAutomationSessions.PipeName(identity)
        };
        m_requests = new EditorAutomationRequestLedger(identity, options.maximumRememberedRequests, options.responseCacheBytes);
        m_pending = Channel.CreateBounded<PendingRequest>(new BoundedChannelOptions(options.queueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        m_manifest = EditorAutomationSessions.Publish(options.discoveryDirectory, session);
        using (ExecutionContext.SuppressFlow())
        {
            m_listener = ListenAsync();
        }
    }

    /// <summary>
    /// Gets this endpoint's immutable discovery values; connection must still verify the live handshake.
    /// </summary>
    public EditorAutomationSession session { get; }

    /// <summary>
    /// Dispatches a bounded number of queued requests and cancels disconnected clients' unfinished edits.
    /// </summary>
    /// <param name="maximumRequests">
    /// Positive owner-thread work budget for this pump.
    /// </param>
    /// <returns>
    /// Number of messages handled. Repeated requests return their retained result without executing again.
    /// </returns>
    /// <remarks>
    /// A disconnected client whose retirement is still pending stays owned by its connection and is released on a later
    /// pump; other connections continue to be served.
    /// </remarks>
    public int Pump(int maximumRequests = 32)
    {
        EnsureOwner();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_retiring)
        {
            throw new InvalidOperationException("The automation endpoint is retiring.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRequests);
        if (m_listener.IsFaulted)
        {
            throw new InvalidOperationException("The automation listener failed.", m_listener.Exception);
        }
        RetireDisconnected();
        m_requests.ExpireArtifacts();
        CompleteDeferred();
        int handled = 0;
        while (handled < maximumRequests && m_pending.Reader.TryRead(out PendingRequest? pending))
        {
            Dispatch(pending);
            handled++;
        }
        CompleteDeferred();
        RetireDisconnected();
        return handled;
    }

    /// <summary>
    /// Stops accepting work, cancels unfinished client edits and removes this endpoint's discovery record after workers drain.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// Transport workers or action retirement still need their owners; retain this instance and retry on the same thread.
    /// </exception>
    public void Dispose()
    {
        EnsureOwner();
        if (m_disposed)
        {
            return;
        }
        m_retiring = true;
        m_stopping.Cancel();
        foreach (Connection connection in m_connections.Values)
        {
            connection.Close();
            m_requests.Disconnect(connection.id);
            connection.dispatcher?.Dispose();
            connection.dispatcher = null;
        }
        if (!m_listener.IsCompleted || m_connections.Values.Any(static connection => !connection.work.IsCompleted))
        {
            throw new RetirementPendingException("Automation transport workers are draining.");
        }
        foreach (Connection connection in m_connections.Values)
        {
            connection.Release();
        }
        m_connections.Clear();
        foreach (DeferredReply deferred in m_deferred)
        {
            _ = DiscardDeferredAsync(deferred.response);
        }
        m_deferred.Clear();
        m_pending.Writer.TryComplete();
        while (m_pending.Reader.TryRead(out _)) {}
        File.Delete(m_manifest);
        m_stopping.Dispose();
        m_disposed = true;
    }

    private async Task ListenAsync()
    {
        try
        {
            while (!m_stopping.IsCancellationRequested)
            {
                if (m_connections.Count >= m_options.maximumConnections)
                {
                    await Task.Delay(10, m_stopping.Token).ConfigureAwait(false);
                    continue;
                }
                var pipe = new NamedPipeServerStream(
                    session.pipeName,
                    PipeDirection.InOut,
                    m_options.maximumConnections,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                );
                try
                {
                    await pipe.WaitForConnectionAsync(m_stopping.Token).ConfigureAwait(false);
                    var connection = new Connection(pipe, session.sessionID, m_pending.Writer, m_requests, m_stopping.Token);
                    connection.Start();
                    if (!m_connections.TryAdd(connection.id, connection))
                    {
                        connection.Close();
                        throw new InvalidOperationException("An automation connection identity collided.");
                    }
                }
                catch
                {
                    pipe.Dispose();
                    throw;
                }
            }
        }
        catch (OperationCanceledException) when (m_stopping.IsCancellationRequested) {}
    }

    private void Dispatch(PendingRequest pending)
    {
        bool deferred = false;
        try
        {
            Dispatch(pending, ref deferred);
        }
        finally
        {
            if (!deferred)
            {
                pending.connection.CompleteRequest(pending.request.requestID);
            }
        }
    }

    private void Dispatch(
        PendingRequest pending,
        ref bool deferred
    ) {
        EditorAutomationRequest request = pending.request;
        Connection connection = pending.connection;
        if (request.operation == "hello")
        {
            connection.Reply(new EditorAutomationResponse
            {
                requestID = request.requestID,
                sessionID = session.sessionID,
                status = "Succeeded",
                data = EditorAutomationProtocol.Capture(session)
            });
            return;
        }
        m_requests.Start(request.requestID);
        EditorAutomationResponse response;
        try
        {
            EditorAutomationReply reply;
            if (pending.cancellationToken.IsCancellationRequested || connection.isClosed)
            {
                reply = new EditorAutomationReply(Reply(request, "Canceled", "The request was canceled before dispatch."));
            }
            else
            {
                connection.dispatcher ??= new EditorAutomationDispatcher(session.sessionID, m_interactions);
                Task<EditorAutomationReply> work = connection.dispatcher.DispatchReplyAsync(request, pending.cancellationToken);
                if (!work.IsCompleted)
                {
                    m_requests.Defer(request.requestID);
                    m_deferred.Add(new DeferredReply(connection, request, work));
                    deferred = true;
                    return;
                }
                reply = work.GetAwaiter().GetResult();
            }
            response = m_requests.Complete(reply, connection.isClosed ? null : connection.id);
        }
        catch (Exception exception) when (RetirementPendingException.Find(exception) is not null)
        {
            _ = m_requests.Complete(
                new EditorAutomationReply(Reply(request, "Indeterminate", "The admitted operation could not finish retirement.")),
                null
            );
            connection.Close();
            throw;
        }
        catch (Exception exception)
        {
            response = Reply(request, "Indeterminate", $"The admitted operation did not produce a retained outcome: {exception.Message}");
            response = m_requests.Complete(new EditorAutomationReply(response), connection.isClosed ? null : connection.id);
        }
        connection.Reply(response);
    }

    private void CompleteDeferred()
    {
        for (int index = 0; index < m_deferred.Count;)
        {
            DeferredReply deferred = m_deferred[index];
            if (!deferred.response.IsCompleted)
            {
                index++;
                continue;
            }
            m_deferred.RemoveAt(index);
            EditorAutomationReply reply = deferred.response.IsCompletedSuccessfully
                                          ? deferred.response.Result
                                          : new EditorAutomationReply(
                                              Reply(
                                                  deferred.request,
                                                  "Indeterminate",
                                                  "The admitted operation did not produce a retained outcome: "
                                                  + (deferred.response.Exception?.GetBaseException().Message ?? "it was canceled.")
                                              )
                                          );
            try
            {
                Connection connection = deferred.connection;
                connection.Reply(m_requests.Complete(reply, connection.isClosed ? null : connection.id));
            }
            finally
            {
                deferred.connection.CompleteRequest(deferred.request.requestID);
            }
        }
    }

    private void RetireDisconnected()
    {
        foreach (Connection connection in m_connections.Values)
        {
            if (!connection.isClosed)
            {
                continue;
            }
            m_requests.Disconnect(connection.id);
            if (!TryRetireDispatcher(connection))
            {
                continue;
            }
            if (connection.work.IsCompleted && m_connections.TryRemove(connection.id, out _))
            {
                connection.Release();
                if (connection.work.IsFaulted)
                {
                    throw new InvalidOperationException("An automation transport worker failed.", connection.work.Exception);
                }
            }
        }
    }

    private EditorAutomationResponse Reply(
        EditorAutomationRequest request,
        string status,
        string message
    ) => new()
    {
        requestID = request.requestID,
        sessionID = session.sessionID,
        status = status,
        message = message
    };

    private void EnsureOwner()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Automation server ownership belongs to the Editor thread.");
        }
    }

    private static async Task DiscardDeferredAsync(Task<EditorAutomationReply> completion)
    {
        try
        {
            EditorAutomationReply reply = await completion.ConfigureAwait(false);
            reply.payload?.DiscardBufferedBytes();
        }
        catch (Exception)
        {
            // A stopped endpoint has no recipient for a failed completion.
        }
    }

    private static bool TryRetireDispatcher(Connection connection)
    {
        try
        {
            connection.dispatcher?.Dispose();
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            // The dispatcher keeps its action client while that client's owners advance retirement; a later pump retries.
            return false;
        }
        connection.dispatcher = null;
        return true;
    }
}
