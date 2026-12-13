using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

public sealed partial class EditorAutomationServer
{
    private sealed record PendingRequest(
        Connection connection,
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    );

    private sealed record DeferredReply(
        Connection connection,
        EditorAutomationRequest request,
        Task<EditorAutomationReply> response
    );

    private sealed class Connection
    {
        private const int MAX_ACTIVE_REQUESTS = 32;
        private const int MAX_REPLIES = 16;

        private static readonly TimeSpan REPLY_LIFETIME = TimeSpan.FromSeconds(5);

        private readonly EditorAutomationFrames m_editorAutomationFrames = new();
        private readonly EditorAutomationProtocol m_editorAutomationProtocol = new();
        private readonly NamedPipeServerStream m_pipe;
        private readonly EditorAutomationSession m_session;
        private readonly ChannelWriter<PendingRequest> m_pending;
        private readonly EditorAutomationRequestLedger m_requests;
        private readonly CancellationTokenSource m_stopping;
        private readonly Dictionary<Guid, CancellationTokenSource> m_active = [];

        private readonly Channel<QueuedReply> m_responses = Channel.CreateBounded<QueuedReply>(new BoundedChannelOptions(MAX_REPLIES)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        private int m_closed;
        private int m_stagedReplies;

        internal Connection(
            NamedPipeServerStream pipe,
            EditorAutomationSession session,
            ChannelWriter<PendingRequest> pending,
            EditorAutomationRequestLedger requests,
            CancellationToken cancellationToken
        ) {
            m_pipe = pipe;
            m_session = session;
            m_pending = pending;
            m_requests = requests;
            m_stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        internal Guid id { get; } = Guid.NewGuid();
        internal Task work { get; private set; } = Task.CompletedTask;
        internal bool isClosed => Volatile.Read(ref m_closed) != 0;
        internal EditorAutomationDispatcher? dispatcher { get; set; }

        internal void Start() => work = RunAsync();

        internal void Reply(
            EditorAutomationResponse response,
            Guid? artifactRequestID = null
        ) {
            if (isClosed)
            {
                return;
            }
            if (Interlocked.Increment(ref m_stagedReplies) > MAX_REPLIES)
            {
                _ = Interlocked.Decrement(ref m_stagedReplies);
                Close();
                return;
            }

            EditorAutomationRequestLedger.ArtifactTransfer? transfer = null;
            bool queued = false;
            try
            {
                long admittedAt = TimeProvider.System.GetTimestamp();
                byte[] frame = m_requests.WriteReply(response, artifactRequestID ?? response.requestID, id, out transfer);
                queued = m_responses.Writer.TryWrite(new QueuedReply(frame, transfer, admittedAt));
                if (!queued)
                {
                    Close();
                }
            }
            finally
            {
                if (!queued)
                {
                    ReleaseReply(transfer);
                }
            }
        }

        internal void Close()
        {
            if (Interlocked.Exchange(ref m_closed, 1) == 0)
            {
                m_responses.Writer.TryComplete();
                m_stopping.Cancel();
                m_pipe.Dispose();
            }
        }

        internal void Release()
        {
            Close();
            lock (m_active)
            {
                foreach (CancellationTokenSource request in m_active.Values)
                {
                    request.Dispose();
                }
                m_active.Clear();
            }
            m_stopping.Dispose();
        }

        internal void CompleteRequest(Guid requestID)
        {
            lock (m_active)
            {
                if (m_active.Remove(requestID, out CancellationTokenSource? request))
                {
                    request.Dispose();
                }
            }
        }

        private async Task RunAsync()
        {
            Task reading = ReadAsync();
            Task writing = WriteAsync();
            try
            {
                await Task.WhenAny(reading, writing).ConfigureAwait(false);
            }
            finally
            {
                Close();
            }
            try
            {
                await Task.WhenAll(reading, writing).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException
                                              or JsonException or ArgumentException or ChannelClosedException)
            {
                // Broken, canceled or malformed peers release only their own transport and pending edit.
            }
        }

        private async Task ReadAsync()
        {
            while (!m_stopping.IsCancellationRequested)
            {
                byte[]? bytes = await m_editorAutomationFrames.ReadAsync(m_pipe, m_stopping.Token).ConfigureAwait(false);
                if (bytes is null)
                {
                    return;
                }
                Admit(m_editorAutomationProtocol.ReadRequest(bytes));
            }
        }

        private void Admit(EditorAutomationRequest request)
        {
            if (request.operation == "cancel-request")
            {
                if (request.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
                    || request.sessionID != m_session.sessionID || request.resultRequestID == Guid.Empty
                ) {
                    Close();
                    return;
                }
                lock (m_active)
                {
                    if (m_active.TryGetValue(request.resultRequestID, out CancellationTokenSource? target))
                    {
                        target.Cancel();
                    }
                }
                return;
            }

            if (request.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
                || request.sessionID != m_session.sessionID || request.requestID == Guid.Empty
            ) {
                Reply(Refuse(request, "InvalidRequest", "The endpoint, protocol or request identity does not match."));
                return;
            }
            if (request.operation == "result")
            {
                Reply(m_requests.Lookup(request.resultRequestID, request.requestID), request.resultRequestID);
                return;
            }

            EditorAutomationResponse response;
            lock (m_active)
            {
                if (m_active.ContainsKey(request.requestID))
                {
                    response = Refuse(request, "Conflict", "A request with this identity is already active on this connection.");
                }
                else if (m_active.Count >= MAX_ACTIVE_REQUESTS)
                {
                    response = Refuse(
                        request,
                        "Unavailable",
                        "This connection's active request limit was reached; no operation was executed."
                    );
                }
                else if (request.operation == "hello")
                {
                    response = new EditorAutomationResponse
                    {
                        requestID = request.requestID,
                        sessionID = m_session.sessionID,
                        status = "Succeeded",
                        data = EditorAutomationProtocol.Capture(m_session)
                    };
                }
                else
                {
                    CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(m_stopping.Token);
                    m_active.Add(request.requestID, source);
                    var pending = new PendingRequest(this, request, source.Token);
                    EditorAutomationResponse? refused = m_requests.Admit(request, () => m_pending.TryWrite(pending));
                    if (refused is null)
                    {
                        return;
                    }
                    m_active.Remove(request.requestID);
                    source.Dispose();
                    response = refused;
                }
            }
            Reply(response);
        }

        private EditorAutomationResponse Refuse(
            EditorAutomationRequest request,
            string status,
            string message
        ) => new()
        {
            requestID = request.requestID,
            sessionID = m_session.sessionID,
            status = status,
            message = message
        };

        private async Task WriteAsync()
        {
            try
            {
                await foreach (QueuedReply reply in m_responses.Reader.ReadAllAsync(m_stopping.Token).ConfigureAwait(false))
                {
                    try
                    {
                        TimeSpan remaining = REPLY_LIFETIME - TimeProvider.System.GetElapsedTime(reply.queuedAt);
                        if (remaining <= TimeSpan.Zero)
                        {
                            return;
                        }
                        using CancellationTokenSource flush = CancellationTokenSource.CreateLinkedTokenSource(m_stopping.Token);
                        if (reply.transfer is { } transfer)
                        {
                            TimeSpan lifetime = transfer.remainingLifetime;
                            if (lifetime <= TimeSpan.Zero)
                            {
                                EditorAutomationResponse receipt = m_editorAutomationProtocol.ReadResponse(reply.bytes);
                                byte[] expired = m_editorAutomationProtocol.WriteResponse(
                                    receipt with
                                    {
                                        artifact = EditorAutomationProtocol.Omit(
                                            receipt.artifact!,
                                            EditorAutomationArtifactOmissionReason.Expired
                                        )
                                    }
                                );
                                flush.CancelAfter(remaining);
                                await m_editorAutomationFrames.WriteAsync(m_pipe, expired, flush.Token).ConfigureAwait(false);
                                continue;
                            }
                            flush.CancelAfter(lifetime < remaining ? lifetime : remaining);
                            await m_editorAutomationFrames.WriteAsync(m_pipe, reply.bytes, flush.Token).ConfigureAwait(false);
                            await m_editorAutomationFrames.WriteArtifactAsync(m_pipe, transfer.payload, flush.Token).ConfigureAwait(false);
                            continue;
                        }
                        flush.CancelAfter(remaining);
                        await m_editorAutomationFrames.WriteAsync(m_pipe, reply.bytes, flush.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        ReleaseReply(reply.transfer);
                    }
                }
            }
            finally
            {
                m_responses.Writer.TryComplete();
                while (m_responses.Reader.TryRead(out QueuedReply abandoned))
                {
                    ReleaseReply(abandoned.transfer);
                }
                Close();
            }
        }

        private void ReleaseReply(EditorAutomationRequestLedger.ArtifactTransfer? transfer)
        {
            try
            {
                transfer?.Dispose();
            }
            finally
            {
                _ = Interlocked.Decrement(ref m_stagedReplies);
            }
        }

        private readonly record struct QueuedReply(
            byte[] bytes,
            EditorAutomationRequestLedger.ArtifactTransfer? transfer,
            long queuedAt
        );
    }
}
