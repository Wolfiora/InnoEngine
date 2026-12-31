using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Exchanges bounded, length-prefixed frames over a private duplex connection.
/// The connection owner must close both streams if a frame operation fails.
/// </summary>
public sealed class ScriptExecutionChannel
{
    /// <summary>
    /// Maximum encoded size of one editor message, including metadata, across transport frames.
    /// </summary>
    public const int MESSAGE_LIMIT = 64 * 1024 * 1024;

    internal const int FRAME_LIMIT = 4 * 1024 * 1024;
    private const int CHUNK_SIZE = 256 * 1024;
    private const int PRESENTATION_LIMIT = 128;
    private const int FAILURE_LIMIT = 4096;

    private readonly Stream m_input;
    private readonly Stream m_output;
    private Action<ReadOnlyMemory<byte>>? m_receivePresentation;
    private Task<int>? m_nextHeader;
    private ExceptionDispatchInfo? m_readFailure;
    private Task? m_pendingWrite;

    /// <summary>
    /// Wraps caller-owned streams for a connection with one reader and one writer.
    /// </summary>
    /// <param name="input">
    /// The stream receiving frames from the peer.
    /// </param>
    /// <param name="output">
    /// The stream sending frames to the peer.
    /// </param>
    public ScriptExecutionChannel(
        Stream input,
        Stream output
    ) {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        m_input = input;
        m_output = output;
    }

    /// <summary>
    /// Gets the worker's bounded diagnostic for the most recent hierarchy or checkpoint request on this connection.
    /// A successful snapshot clears the diagnostic.
    /// </summary>
    public string? snapshotRejection { get; internal set; }

    /// <summary>
    /// Reads one complete frame after checking its declared length.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels the pending read.
    /// </param>
    /// <returns>
    /// The caller-owned payload, or null when the peer closed before the next header.
    /// </returns>
    public ValueTask<byte[]?> ReadAsync(CancellationToken cancellationToken = default)
        => ReadAsync(FRAME_LIMIT, cancellationToken);

    /// <summary>
    /// Sends one complete frame. The payload must stay unchanged through completion.
    /// </summary>
    /// <param name="payload">
    /// The bounded nonempty frame payload.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the pending write.
    /// </param>
    /// <returns>
    /// A task that completes once the frame has been flushed.
    /// </returns>
    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default
    ) {
        ValidateLength(payload.Length, FRAME_LIMIT);
        await WriteFrameAsync(payload.Length, payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a platform-owned presentation offer ahead of a regular reply on the authenticated worker channel.
    /// </summary>
    /// <param name="payload">
    /// The bounded platform metadata. It does not include pixels.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the pending write and invalidates the channel on interruption.
    /// </param>
    /// <returns>
    /// The completion of the offer write.
    /// </returns>
    public ValueTask WritePresentationAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default
    ) {
        ValidateLength(payload.Length, PRESENTATION_LIMIT);
        // The single producer may advance while the transport finishes an offer.
        // The next offer or control reply must join this write before using the stream.
        m_pendingWrite = WriteFrameAsync(-payload.Length, payload, cancellationToken).AsTask();
        return new ValueTask(m_pendingWrite);
    }

    /// <summary>
    /// Installs the host presentation consumer after authentication, before reading any worker replies.
    /// </summary>
    /// <param name="receive">
    /// Consumes offer bytes independently of control requests, in wire order before the following reply.
    /// </param>
    public void ReceivePresentation(Action<ReadOnlyMemory<byte>> receive)
    {
        ArgumentNullException.ThrowIfNull(receive);
        if (m_receivePresentation is not null)
        {
            throw new InvalidOperationException("The execution channel already has a presentation consumer.");
        }
        m_receivePresentation = receive;
        BeginHeaderRead();
    }

    /// <summary>
    /// Reports a terminal worker failure before resource retirement can delay connection closure.
    /// </summary>
    /// <param name="reason">
    /// The bounded diagnostic sent to the authenticated owner.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the terminal write.
    /// </param>
    /// <returns>
    /// Completion of the final diagnostic frame.
    /// </returns>
    public ValueTask WriteFailureAsync(
        string reason,
        CancellationToken cancellationToken
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        byte[] bytes = Encoding.UTF8.GetBytes(reason.AsSpan(0, Math.Min(reason.Length, FAILURE_LIMIT / 3)).ToString());
        return WriteFrameAsync(-PRESENTATION_LIMIT - bytes.Length, bytes, cancellationToken);
    }

    internal async ValueTask<byte[]?> ReadAsync(
        int maximumLength,
        CancellationToken cancellationToken
    ) {
        int length = await ReadFrameLengthAsync(cancellationToken).ConfigureAwait(false);
        if (length == 0)
        {
            return null;
        }
        ValidateLength(length, maximumLength);
        byte[] payload = GC.AllocateUninitializedArray<byte>(length);
        await m_input.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        BeginHeaderRead();
        return payload;
    }

    internal async ValueTask ReadFrameIntoAsync(
        Memory<byte> payload,
        CancellationToken cancellationToken
    ) {
        int length = await ReadFrameLengthAsync(cancellationToken).ConfigureAwait(false);
        if (length == 0)
        {
            throw new EndOfStreamException("The script execution pipe closed before receiving the expected frame.");
        }
        if (length != payload.Length)
        {
            throw new InvalidDataException("The script execution frame length differs from its declared segment length.");
        }
        await m_input.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        BeginHeaderRead();
    }

    internal async ValueTask WritePayloadAsync(
        ReadOnlyMemory<byte> pending,
        CancellationToken cancellationToken
    ) {
        while (!pending.IsEmpty)
        {
            int length = Math.Min(pending.Length, CHUNK_SIZE);
            await WriteAsync(pending[..length], cancellationToken).ConfigureAwait(false);
            pending = pending[length..];
        }
    }

    internal async ValueTask ReadPayloadAsync(
        Memory<byte> pending,
        CancellationToken cancellationToken
    ) {
        while (!pending.IsEmpty)
        {
            int length = Math.Min(pending.Length, CHUNK_SIZE);
            await ReadFrameIntoAsync(pending[..length], cancellationToken).ConfigureAwait(false);
            pending = pending[length..];
        }
    }

    internal ValueTask WriteDetachedAsync(
        Func<ReadOnlyMemory<byte>> encode,
        Func<Func<Task>, CancellationToken, Task> schedule,
        CancellationToken cancellationToken
    ) {
        Task? previous = m_pendingWrite;
        m_pendingWrite = schedule(SendAsync, cancellationToken);
        return new ValueTask(m_pendingWrite);

        async Task SendAsync()
        {
            ReadOnlyMemory<byte> payload = encode();
            ValidateLength(payload.Length, FRAME_LIMIT);
            if (previous is not null)
            {
                await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            await WriteFrameCoreAsync(payload.Length, payload, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask WriteFrameAsync(
        int length,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken
    ) {
        if (m_pendingWrite is { } previous)
        {
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        await WriteFrameCoreAsync(length, payload, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask WriteFrameCoreAsync(
        int length,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken
    ) {
        if (length is >= -PRESENTATION_LIMIT and < 0)
        {
            var offer = new byte[sizeof(int) + payload.Length];
            BinaryPrimitives.WriteInt32LittleEndian(offer, length);
            payload.CopyTo(offer.AsMemory(sizeof(int)));
            await m_output.WriteAsync(offer, cancellationToken).ConfigureAwait(false);
            await m_output.FlushAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        await m_output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await m_output.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await m_output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private void BeginHeaderRead()
    {
        // Keep exactly one reader. It drains offers and stops at the next reply header,
        // leaving payload allocation and segment bounds to the requesting operation.
        if (m_receivePresentation is not null)
        {
            m_nextHeader = ReadAheadAsync();
        }
    }

    private async Task<int> ReadAheadAsync()
    {
        try
        {
            return await ReadHeaderAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            // Stream disposal can end a generation without a subsequent control request.
            m_readFailure = ExceptionDispatchInfo.Capture(failure);
            return 0;
        }
    }

    private async ValueTask<int> ReadFrameLengthAsync(CancellationToken cancellationToken)
    {
        if (m_nextHeader is not { } pending)
        {
            return await ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
        }
        int length = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
        m_readFailure?.Throw();
        return length;
    }

    private async ValueTask<int> ReadHeaderAsync(CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        while (true)
        {
            int first = await m_input.ReadAsync(header, cancellationToken).ConfigureAwait(false);
            if (first == 0)
            {
                return 0;
            }
            await m_input.ReadExactlyAsync(header.AsMemory(first), cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is >= -PRESENTATION_LIMIT and < 0 && m_receivePresentation is { } receive)
            {
                var presentation = new byte[-length];
                await m_input.ReadExactlyAsync(presentation, cancellationToken).ConfigureAwait(false);
                receive(presentation);
                continue;
            }
            if (length is < -PRESENTATION_LIMIT and >= -(PRESENTATION_LIMIT + FAILURE_LIMIT))
            {
                var failure = new byte[-length - PRESENTATION_LIMIT];
                await m_input.ReadExactlyAsync(failure, cancellationToken).ConfigureAwait(false);
                throw new InvalidDataException(Encoding.UTF8.GetString(failure));
            }
            ValidateLength(length, FRAME_LIMIT);
            return length;
        }
    }

    private static void ValidateLength(
        int length,
        int maximumLength
    ) {
        if (length <= 0 || length > maximumLength)
        {
            throw new InvalidDataException("The script execution frame exceeds the protocol bounds.");
        }
    }
}
