using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Exchanges ordered Play barriers on one authenticated worker connection. Each peer owns a separate instance.
/// </summary>
/// <param name="identity">
/// The authenticated session and generation. Retire the control with the connection.
/// </param>
public sealed class ScriptExecutionControl(ScriptExecutionIdentity identity)
{
    internal const byte COMMAND = 26;
    internal const int HEADER_SIZE = 1 + 16 + 2 * sizeof(long) + 1 + 4 * sizeof(int);
    private const int RECEIPT_SIZE = 2 * sizeof(long) + 2 * sizeof(int) + 1;

    internal const int STAMP_SIZE = 16 + 2 * sizeof(long);

    private readonly ScriptExecutionFrame m_frames = new();
    private long m_sequence;

    /// <summary>
    /// Admits the next Inspector request and returns its payload only after checking generation and operation identity.
    /// </summary>
    /// <param name="message">
    /// The stamped inspection received from the private connection.
    /// </param>
    /// <returns>
    /// The persistent target and any serialized changes.
    /// </returns>
    public ReadOnlyMemory<byte> AdmitInspection(ReadOnlyMemory<byte> message)
    {
        if (message.Length < STAMP_SIZE + 16 || !Matches(message.Span))
        {
            throw new InvalidDataException("Stale or duplicated inspection request.");
        }
        m_sequence++;
        return message[STAMP_SIZE..];
    }

    /// <summary>
    /// Sends one request and validates the exact receipt before admitting the next operation.
    /// </summary>
    /// <param name="channel">
    /// The generation's private channel.
    /// </param>
    /// <param name="operation">
    /// The requested simulation barrier.
    /// </param>
    /// <param name="frames">
    /// The positive fixed-step count for a step, or zero for other operations.
    /// </param>
    /// <param name="input">
    /// The snapshot for the next frame only.
    /// </param>
    /// <param name="size">
    /// Requested surface dimensions or zero for a hidden viewport.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the connection on interruption.
    /// </param>
    /// <returns>
    /// The worker's completed frame and current presentation state.
    /// </returns>
    public async ValueTask<ScriptExecutionReceipt> ExchangeAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionOperation operation,
        int frames,
        ReadOnlyMemory<byte> input,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        Validate(operation, frames, size, input.Length);
        var message = new byte[HEADER_SIZE];
        message[0] = COMMAND;
        Issue(message.AsSpan(1));
        message[33] = (byte)operation;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(34), frames);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(38), size.width);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(42), size.height);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(46), input.Length);
        await channel.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        if (!input.IsEmpty)
        {
            await channel.WriteAsync(input, cancellationToken).ConfigureAwait(false);
        }
        byte[]? response = await channel.ReadAsync(RECEIPT_SIZE + ScriptExecutionTextInput.SIZE, cancellationToken)
            .ConfigureAwait(false);
        if (response is null || response.Length < RECEIPT_SIZE || BinaryPrimitives.ReadInt64LittleEndian(response) != m_sequence
            || response[24] > 1
        ) {
            throw new InvalidDataException("The Play barrier acknowledgement is missing or out of order.");
        }
        long frame = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(8));
        int width = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(20));
        if (frame < 0 || (width != 0 || height != 0) && m_frames.GetPixelSize(width, height) == 0)
        {
            throw new InvalidDataException("The worker acknowledged an invalid frame or surface.");
        }
        return new ScriptExecutionReceipt(
            frame,
            response[24] != 0,
            width == 0 ? null : (width, height),
            m_frames.ReadTextInput(response.AsSpan(RECEIPT_SIZE))
        );
    }

    /// <summary>
    /// Admits only the next operation of the bound Play generation on the worker thread.
    /// </summary>
    /// <param name="message">
    /// The control frame received from the Editor.
    /// </param>
    /// <returns>
    /// The validated operation and borrowed input for its first frame.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The message is malformed, stale or duplicated.
    /// </exception>
    public (
        ScriptExecutionOperation operation,
        int frames,
        ReadOnlyMemory<byte> input,
        (int width, int height) size
    ) Admit(ReadOnlyMemory<byte> message)
    {
        ReadOnlySpan<byte> bytes = message.Span;
        if (bytes.Length < HEADER_SIZE || bytes[0] != COMMAND || !Matches(bytes[1..]))
        {
            throw new InvalidDataException("The operation does not address the next Play barrier.");
        }
        ScriptExecutionOperation operation = (ScriptExecutionOperation)bytes[33];
        int frames = BinaryPrimitives.ReadInt32LittleEndian(bytes[34..]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes[38..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(bytes[42..]);
        if (BinaryPrimitives.ReadInt32LittleEndian(bytes[46..]) != bytes.Length - HEADER_SIZE)
        {
            throw new InvalidDataException("The Play barrier input does not match its declared size.");
        }
        Validate(operation, frames, (width, height), bytes.Length - HEADER_SIZE);
        m_sequence++;
        return (operation, frames, message[HEADER_SIZE..], (width, height));
    }

    /// <summary>
    /// Acknowledges the admitted operation after simulation has reached its barrier.
    /// </summary>
    /// <param name="channel">
    /// The worker connection.
    /// </param>
    /// <param name="receipt">
    /// Detached presentation and frame data.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the connection on interruption.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement has been flushed.
    /// </returns>
    public ValueTask ReplyAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionReceipt receipt,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        var response = new byte[RECEIPT_SIZE + (receipt.textInput is null ? 0 : ScriptExecutionTextInput.SIZE)];
        BinaryPrimitives.WriteInt64LittleEndian(response, m_sequence);
        BinaryPrimitives.WriteInt64LittleEndian(response.AsSpan(8), receipt.frame);
        if (receipt.presentedSize is { } size)
        {
            BinaryPrimitives.WriteInt32LittleEndian(response.AsSpan(16), size.width);
            BinaryPrimitives.WriteInt32LittleEndian(response.AsSpan(20), size.height);
        }
        response[24] = receipt.changed ? (byte)1 : (byte)0;
        receipt.textInput?.Write(response.AsSpan(RECEIPT_SIZE));
        return channel.WriteAsync(response, cancellationToken);
    }

    internal long sequence => m_sequence;

    internal void Issue(Span<byte> stamp)
    {
        identity.sessionID.TryWriteBytes(stamp);
        BinaryPrimitives.WriteInt64LittleEndian(stamp[16..], identity.generation);
        BinaryPrimitives.WriteInt64LittleEndian(stamp[24..], checked(++m_sequence));
    }

    private bool Matches(ReadOnlySpan<byte> stamp)
        => new Guid(stamp[..16]) == identity.sessionID
           && BinaryPrimitives.ReadInt64LittleEndian(stamp[16..]) == identity.generation
           && BinaryPrimitives.ReadInt64LittleEndian(stamp[24..]) == checked(m_sequence + 1);

    private void Validate(
        ScriptExecutionOperation operation,
        int frames,
        (int width, int height) size,
        int length
    ) {
        if (!Enum.IsDefined(operation)
            || (operation == ScriptExecutionOperation.Step ? frames is < 1 or > 100_000 : frames != 0)
            || length > ScriptExecutionFrame.INPUT_BYTES_LIMIT
            || size != default && m_frames.GetPixelSize(size.width, size.height) == 0
            || operation is ScriptExecutionOperation.Resume or ScriptExecutionOperation.Pause && (length != 0 || size != default)
        ) {
            throw new InvalidDataException("Invalid Play barrier request.");
        }
    }
}

/// <summary>
/// Identifies a simulation operation on the published Play world.
/// </summary>
public enum ScriptExecutionOperation : byte
{
    /// <summary>
    /// Starts the independent worker clock.
    /// </summary>
    Resume,
    /// <summary>
    /// Stops the worker clock after the current frame.
    /// </summary>
    Pause,
    /// <summary>
    /// Supplies input and surface dimensions to the running clock.
    /// </summary>
    Sample,
    /// <summary>
    /// Advances an exact number of fixed frames while paused.
    /// </summary>
    Step
}
