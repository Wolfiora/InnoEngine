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
    private const int REQUEST_VIEWPORTS_OFFSET = 1 + STAMP_SIZE + 1 + sizeof(int);
    private const int SCENE_NAVIGATION_OFFSET = REQUEST_VIEWPORTS_OFFSET + ScriptExecutionViewports.SIZE;
    internal const int INPUT_LENGTH_OFFSET = SCENE_NAVIGATION_OFFSET + ScriptExecutionSceneNavigation.SIZE;
    internal const int HEADER_SIZE = INPUT_LENGTH_OFFSET + sizeof(int);
    private const int RECEIPT_VIEWPORTS_OFFSET = 2 * sizeof(long);
    private const int RECEIPT_FLAGS_OFFSET = RECEIPT_VIEWPORTS_OFFSET + ScriptExecutionViewports.SIZE;
    private const int RECEIPT_SIZE = RECEIPT_FLAGS_OFFSET + 1;
    private const byte CHANGED = 1;
    private const byte PRESENTATION_PENDING = 2;

    internal const int STAMP_SIZE = 16 + 2 * sizeof(long);

    private long m_sequence;

    /// <summary>
    /// Checks that a scene edit addresses the next operation on this generation before exposing its payload.
    /// </summary>
    /// <param name="message">
    /// The generation-stamped request read from the private connection.
    /// </param>
    /// <returns>
    /// The detached scene edit payload.
    /// </returns>
    public ReadOnlyMemory<byte> AdmitSceneEdit(ReadOnlyMemory<byte> message)
    {
        if (message.Length <= STAMP_SIZE || !Matches(message.Span))
        {
            throw new InvalidDataException("The scene edit does not address the next operation in this generation.");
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
    /// <param name="viewports">
    /// Requested viewport dimensions; hidden viewports are absent.
    /// </param>
    /// <param name="sceneNavigation">
    /// Output-local camera input for a visible Scene viewport, independent of simulation input.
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
        ScriptExecutionViewports viewports,
        ScriptExecutionSceneNavigation sceneNavigation,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        Validate(operation, frames, viewports, input.Length, sceneNavigation);
        var message = new byte[HEADER_SIZE];
        message[0] = COMMAND;
        Issue(message.AsSpan(1));
        message[33] = (byte)operation;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(34), frames);
        viewports.Write(message.AsSpan(REQUEST_VIEWPORTS_OFFSET));
        sceneNavigation.Write(message.AsSpan(SCENE_NAVIGATION_OFFSET));
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(INPUT_LENGTH_OFFSET), input.Length);
        await channel.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        if (!input.IsEmpty)
        {
            await channel.WriteAsync(input, cancellationToken).ConfigureAwait(false);
        }
        byte[]? response = await channel.ReadAsync(RECEIPT_SIZE + ScriptExecutionTextInput.SIZE, cancellationToken)
            .ConfigureAwait(false);
        if (response is null || response.Length < RECEIPT_SIZE || BinaryPrimitives.ReadInt64LittleEndian(response) != m_sequence
        ) {
            throw new InvalidDataException("The Play barrier acknowledgement is missing or out of order.");
        }
        byte flags = response[RECEIPT_FLAGS_OFFSET];
        bool presentationPending = (flags & PRESENTATION_PENDING) != 0;
        long frame = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(8));
        if (frame < 0 || (flags & ~(CHANGED | PRESENTATION_PENDING)) != 0
            || presentationPending && (operation is not (ScriptExecutionOperation.Present or ScriptExecutionOperation.PreviewProperties)
                                       || viewports == default)
        ) {
            throw new InvalidDataException("The worker acknowledged an invalid frame or surface.");
        }
        return new ScriptExecutionReceipt(
            frame,
            (flags & CHANGED) != 0,
            ScriptExecutionViewports.Read(response.AsSpan(RECEIPT_VIEWPORTS_OFFSET)),
            ScriptExecutionTextInput.Read(response.AsSpan(RECEIPT_SIZE)),
            presentationPending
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
        ScriptExecutionViewports viewports,
        ScriptExecutionSceneNavigation sceneNavigation
    ) Admit(ReadOnlyMemory<byte> message)
    {
        ReadOnlySpan<byte> bytes = message.Span;
        if (bytes.Length < HEADER_SIZE || bytes[0] != COMMAND || !Matches(bytes[1..]))
        {
            throw new InvalidDataException("The operation does not address the next Play barrier.");
        }
        ScriptExecutionOperation operation = (ScriptExecutionOperation)bytes[33];
        int frames = BinaryPrimitives.ReadInt32LittleEndian(bytes[34..]);
        ScriptExecutionViewports viewports = ScriptExecutionViewports.Read(bytes[REQUEST_VIEWPORTS_OFFSET..]);
        ScriptExecutionSceneNavigation sceneNavigation = ScriptExecutionSceneNavigation.Read(bytes[SCENE_NAVIGATION_OFFSET..]);
        if (BinaryPrimitives.ReadInt32LittleEndian(bytes[INPUT_LENGTH_OFFSET..]) != bytes.Length - HEADER_SIZE)
        {
            throw new InvalidDataException("The Play barrier input does not match its declared size.");
        }
        Validate(operation, frames, viewports, bytes.Length - HEADER_SIZE, sceneNavigation);
        m_sequence++;
        return (operation, frames, message[HEADER_SIZE..], viewports, sceneNavigation);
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
        receipt.presentedViewports.Write(response.AsSpan(RECEIPT_VIEWPORTS_OFFSET));
        response[RECEIPT_FLAGS_OFFSET] = (byte)(
            (receipt.changed ? CHANGED : 0) | (receipt.presentationPending ? PRESENTATION_PENDING : 0)
        );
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
        ScriptExecutionViewports viewports,
        int length,
        ScriptExecutionSceneNavigation sceneNavigation
    ) {
        if (!Enum.IsDefined(operation)
            || (operation == ScriptExecutionOperation.Step ? frames is < 1 or > 100_000 : frames != 0)
            || length > ScriptExecutionFrame.INPUT_BYTES_LIMIT
            || !viewports.isValid
            || !sceneNavigation.isValid
            || sceneNavigation != default && (viewports.scene is null
                                              || operation is not (ScriptExecutionOperation.Sample
                                                                   or ScriptExecutionOperation.SampleAndCapture
                                                                   or ScriptExecutionOperation.Present
                                                                   or ScriptExecutionOperation.PreviewProperties))
            || operation is ScriptExecutionOperation.Resume or ScriptExecutionOperation.Pause && (length != 0 || viewports != default)
            || operation == ScriptExecutionOperation.Present && length != 0
            || operation == ScriptExecutionOperation.PreviewProperties && length == 0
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
    Step,
    /// <summary>
    /// Renders the visible viewports without advancing the paused world.
    /// </summary>
    Present,
    /// <summary>
    /// Samples a running frame and requests its recovery snapshot on the generation's independent connection.
    /// </summary>
    SampleAndCapture,
    /// <summary>
    /// Presents a bounded set of property replacements without advancing or committing the paused world.
    /// </summary>
    PreviewProperties
}
