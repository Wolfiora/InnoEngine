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
        Task<EditorAutomationResponse> response
    );

    private sealed class Connection
    {
        private const int C_MAX_ACTIVE_REQUESTS = 32;
        private readonly NamedPipeServerStream m_pipe;
        private readonly Guid m_sessionID;
        private readonly ChannelWriter<PendingRequest> m_pending;
        private readonly EditorAutomationRequestLedger m_requests;
        private readonly CancellationTokenSource m_stopping;
        private readonly Dictionary<Guid, CancellationTokenSource> m_active = [];

        private readonly Channel<byte[]> m_responses = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        private int m_closed;

        internal Connection(
            NamedPipeServerStream pipe,
            Guid sessionID,
            ChannelWriter<PendingRequest> pending,
            EditorAutomationRequestLedger requests,
            CancellationToken cancellationToken
        ) {
            m_pipe = pipe;
            m_sessionID = sessionID;
            m_pending = pending;
            m_requests = requests;
            m_stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        internal Guid id { get; } = Guid.NewGuid();
        internal Task work { get; private set; } = Task.CompletedTask;
        internal bool isClosed => Volatile.Read(ref m_closed) != 0;
        internal EditorAutomationDispatcher? dispatcher { get; set; }

        internal void Start() => work = RunAsync();

        internal void Reply(EditorAutomationResponse response)
        {
            if (!isClosed && !m_responses.Writer.TryWrite(EditorAutomationProtocol.WriteResponse(response)))
            {
                Close();
            }
        }

        internal void Close()
        {
            if (Interlocked.Exchange(ref m_closed, 1) == 0)
            {
                m_stopping.Cancel();
                m_responses.Writer.TryComplete();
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
                byte[]? bytes = await EditorAutomationFrames.ReadAsync(m_pipe, m_stopping.Token).ConfigureAwait(false);
                if (bytes is null)
                {
                    return;
                }
                Admit(EditorAutomationProtocol.ReadRequest(bytes));
            }
        }

        private void Admit(EditorAutomationRequest request)
        {
            if (request.operation == "cancel-request")
            {
                if (request.protocolVersion != EditorAutomationProtocol.C_PROTOCOL_VERSION
                    || request.sessionID != m_sessionID || request.resultRequestID == Guid.Empty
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

            if (request.protocolVersion != EditorAutomationProtocol.C_PROTOCOL_VERSION
                || request.sessionID != m_sessionID || request.requestID == Guid.Empty
            ) {
                Reply(Refuse(request, "InvalidRequest", "The endpoint, protocol or request identity does not match."));
                return;
            }
            if (request.operation == "result")
            {
                Reply(m_requests.Lookup(request.resultRequestID, request.requestID, id));
                return;
            }

            EditorAutomationResponse response;
            lock (m_active)
            {
                if (m_active.ContainsKey(request.requestID))
                {
                    response = Refuse(request, "Conflict", "A request with this identity is already active on this connection.");
                }
                else if (m_active.Count >= C_MAX_ACTIVE_REQUESTS)
                {
                    response = Refuse(
                        request,
                        "Unavailable",
                        "This connection's active request limit was reached; no operation was executed."
                    );
                }
                else
                {
                    CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(m_stopping.Token);
                    m_active.Add(request.requestID, source);
                    var pending = new PendingRequest(this, request, source.Token);
                    EditorAutomationResponse? refused = request.operation == "hello"
                                                        ? m_pending.TryWrite(pending)
                                                          ? null
                                                          : Refuse(request, "Unavailable", "The Editor request queue is full.")
                                                        : m_requests.Admit(request, id, () => m_pending.TryWrite(pending));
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
            sessionID = m_sessionID,
            status = status,
            message = message
        };

        private async Task WriteAsync()
        {
            await foreach (byte[] bytes in m_responses.Reader.ReadAllAsync(m_stopping.Token).ConfigureAwait(false))
            {
                await EditorAutomationFrames.WriteAsync(m_pipe, bytes, m_stopping.Token).ConfigureAwait(false);
            }
        }
    }
}
