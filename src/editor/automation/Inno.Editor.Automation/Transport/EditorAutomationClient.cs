using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

/// <summary>
/// Owns one same-user connection to an explicitly selected Editor session.
/// </summary>
/// <remarks>
/// Requests are serialized on the connection. Transport failure after sending has an unknown outcome;
/// reconnect and query the original request identity instead of creating another mutation automatically.
/// Disposing or canceling an in-flight exchange disconnects this client and cancels its unfinished edit on the Editor thread.
/// </remarks>
public sealed class EditorAutomationClient : IDisposable
{
    private readonly EditorAutomationProtocol m_editorAutomationProtocol = new();
    private readonly EditorAutomationFrames m_editorAutomationFrames = new();
    private readonly NamedPipeClientStream m_pipe;
    private readonly SemaphoreSlim m_exchange = new(1, 1);
    private readonly object m_lifetime = new();
    private int m_activeExchanges;
    private int m_disposed;

    private EditorAutomationClient(
        EditorAutomationSession session,
        NamedPipeClientStream pipe
    ) {
        this.session = session;
        m_pipe = pipe;
    }

    /// <summary>
    /// Gets the handshaken session's discovery identity.
    /// </summary>
    public EditorAutomationSession session { get; }

    /// <summary>
    /// Sends one owned request and validates its correlated response without automatically retrying mutations.
    /// </summary>
    /// <param name="request">
    /// Explicit request addressed to this session with a nonempty identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission or disconnects an in-flight exchange; already committed edits remain committed.
    /// </param>
    /// <returns>
    /// Independently owned neutral outcome values.
    /// </returns>
    public async Task<EditorAutomationResponse> SendAsync(
        EditorAutomationRequest request,
        CancellationToken cancellationToken = default
    ) => await SendCancelableAsync(request, null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Disconnects this client without changing committed History. Successful repeated calls are harmless.
    /// </summary>
    public void Dispose()
    {
        lock (m_lifetime)
        {
            if (Interlocked.Exchange(ref m_disposed, 1) == 0)
            {
                m_pipe.Dispose();
                if (m_activeExchanges == 0)
                {
                    m_exchange.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Connects to the selected current-user endpoint and verifies the exact live session before returning ownership.
    /// </summary>
    /// <param name="session">
    /// Explicit discovery record. Its project, process and startup identity must also match the live endpoint.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels connection or handshake and releases the partially opened transport.
    /// </param>
    /// <returns>
    /// An owned connected client. The caller must dispose it when finished or disconnected.
    /// </returns>
    public static async Task<EditorAutomationClient> ConnectAsync(
        EditorAutomationSession session,
        CancellationToken cancellationToken = default
    ) {
        var (client, _) = await ConnectWithHandshakeAsync(session, cancellationToken).ConfigureAwait(false);
        return client;
    }

    internal async Task<EditorAutomationResponse> SendCancelableAsync(
        EditorAutomationRequest request,
        CancellationTokenSource? requestCancellation,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(request);
        requestCancellation?.Token.ThrowIfCancellationRequested();
        lock (m_lifetime)
        {
            ObjectDisposedException.ThrowIf(m_disposed != 0, this);
            m_activeExchanges++;
        }
        bool acquired = false;
        try
        {
            if (request.sessionID != session.sessionID || request.requestID == Guid.Empty
                || request.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
            ) {
                throw new ArgumentException("The request must identify this exact live session and protocol.", nameof(request));
            }
            byte[] bytes = m_editorAutomationProtocol.WriteRequest(request);
            await m_exchange.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            ObjectDisposedException.ThrowIf(Volatile.Read(ref m_disposed) != 0, this);
            await m_editorAutomationFrames.WriteAsync(m_pipe, bytes, cancellationToken).ConfigureAwait(false);
            Task<byte[]?> reply = m_editorAutomationFrames.ReadAsync(m_pipe, cancellationToken);
            if (requestCancellation is not null)
            {
                var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration registration = requestCancellation.Token.Register(() => signal.TrySetResult());
                await Task.WhenAny(reply, signal.Task).ConfigureAwait(false);
                if (!reply.IsCompleted)
                {
                    var control = new EditorAutomationRequest
                    {
                        sessionID = session.sessionID,
                        requestID = Guid.NewGuid(),
                        operation = "cancel-request",
                        resultRequestID = request.requestID
                    };
                    try
                    {
                        await m_editorAutomationFrames.WriteAsync(
                            m_pipe,
                            m_editorAutomationProtocol.WriteRequest(control),
                            cancellationToken
                        ).ConfigureAwait(false);
                    }
                    catch
                    {
                        Dispose();
                        try
                        {
                            _ = await reply.ConfigureAwait(false);
                        }
                        catch (Exception failure) when (failure is IOException or OperationCanceledException or ObjectDisposedException) {}
                        throw;
                    }
                }
            }
            byte[] responseBytes = await reply.ConfigureAwait(false)
                                   ?? throw new EndOfStreamException("The Editor disconnected before returning an outcome.");
            EditorAutomationResponse response = m_editorAutomationProtocol.ReadResponse(responseBytes);
            if (response.sessionID != session.sessionID || response.requestID != request.requestID
                || response.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
            ) {
                throw new InvalidDataException("The Editor response does not match the requested session and operation.");
            }
            if (response.artifact is { disposition: EditorAutomationArtifactDisposition.InlineAvailable } artifact)
            {
                if (artifact.base64 is not null || !EditorAutomationProtocol.FitsInlineResponse(responseBytes.Length, artifact.byteCount))
                {
                    throw new InvalidDataException("The Editor advertised an invalid artifact continuation.");
                }
                string encoded = await m_editorAutomationFrames.ReadArtifactAsync(m_pipe, artifact.byteCount, cancellationToken)
                    .ConfigureAwait(false);
                return response with { artifact = artifact with { base64 = encoded } };
            }
            return response;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (acquired)
            {
                m_exchange.Release();
            }
            lock (m_lifetime)
            {
                m_activeExchanges--;
                if (m_disposed != 0 && m_activeExchanges == 0)
                {
                    m_exchange.Dispose();
                }
            }
        }
    }

    internal static async Task<(EditorAutomationClient client, EditorAutomationResponse handshake)> ConnectWithHandshakeAsync(
        EditorAutomationSession session,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(session);
        if (session.sessionID == Guid.Empty || session.protocolVersion != EditorAutomationProtocol.PROTOCOL_VERSION
            || session.pipeName != EditorAutomationSessions.PipeName(session.sessionID)
        ) {
            throw new ArgumentException("The discovery record does not identify a current Editor endpoint.", nameof(session));
        }
        var pipe = new NamedPipeClientStream(
            ".",
            session.pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
        );
        var client = new EditorAutomationClient(session, pipe);
        try
        {
            await pipe.ConnectAsync(2000, cancellationToken).ConfigureAwait(false);
            EditorAutomationResponse response = await client.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "hello"
            }, cancellationToken).ConfigureAwait(false);
            if (response.status != "Succeeded")
            {
                throw new IOException("The Editor rejected this session handshake: " + response.message);
            }
            if (response.data is not { } identity || !JsonElement.DeepEquals(identity, EditorAutomationProtocol.Capture(session)))
            {
                throw new InvalidDataException("The live Editor identity differs from its project discovery record.");
            }
            return (client, response);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
