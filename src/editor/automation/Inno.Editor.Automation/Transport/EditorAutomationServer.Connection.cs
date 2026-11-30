using System;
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
        EditorAutomationRequest request
    );

    private sealed record DeferredReply(
        Connection connection,
        EditorAutomationRequest request,
        Task<EditorAutomationResponse> response
    );

    private sealed class Connection
    {
        private readonly NamedPipeServerStream m_pipe;
        private readonly ChannelWriter<PendingRequest> m_pending;
        private readonly CancellationTokenSource m_stopping;

        private readonly Channel<byte[]> m_responses = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        private int m_closed;

        internal Connection(
            NamedPipeServerStream pipe,
            ChannelWriter<PendingRequest> pending,
            CancellationToken cancellationToken
        ) {
            m_pipe = pipe;
            m_pending = pending;
            m_stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        internal Guid id { get; } = Guid.NewGuid();
        internal Task work { get; private set; } = Task.CompletedTask;
        internal bool isClosed => Volatile.Read(ref m_closed) != 0;
        internal CancellationToken cancellationToken => m_stopping.Token;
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
            m_stopping.Dispose();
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
                EditorAutomationRequest request = EditorAutomationProtocol.ReadRequest(bytes);
                await m_pending.WriteAsync(new PendingRequest(this, request), m_stopping.Token).ConfigureAwait(false);
            }
        }

        private async Task WriteAsync()
        {
            await foreach (byte[] bytes in m_responses.Reader.ReadAllAsync(m_stopping.Token).ConfigureAwait(false))
            {
                await EditorAutomationFrames.WriteAsync(m_pipe, bytes, m_stopping.Token).ConfigureAwait(false);
            }
        }
    }
}
