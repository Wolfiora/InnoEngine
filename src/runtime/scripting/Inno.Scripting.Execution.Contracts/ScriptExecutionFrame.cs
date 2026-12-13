using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Exchanges frame and preparation commands over an authenticated execution channel.
/// </summary>
public sealed class ScriptExecutionFrame
{
    private const byte ADVANCE = 5;
    private const byte ADVANCED = 6;
    private const byte CAPTURE = 7;
    private const byte CAPTURE_ACCEPTED = 8;
    private const byte CAPTURE_REJECTED = 9;
    private const byte RESTORE_PREPARATION = 10;
    private const byte READ_STATE = 11;
    private const byte STATE = 12;
    private const byte STATE_UNAVAILABLE = 13;
    private const byte ADVANCE_WITH_OUTPUT = 14;
    private const byte RENDERED = 15;
    private const byte READ_PROPERTY = 16;
    private const byte PROPERTY = 17;
    private const byte PROPERTY_UNAVAILABLE = 18;
    private const byte OPEN_PREVIEW = 19;
    private const byte ADDRESS_PREVIEW = 20;
    private const byte CLOSE_PREVIEW = 21;
    private const byte INSPECT_OBJECT = 22;
    private const byte EDIT_OBJECT = 23;
    private const byte ADVANCED_WITH_CHANGES = 24;
    private const byte RENDERED_WITH_CHANGES = 25;
    private const byte RENDER_PREVIEW = 28;
    private const byte INSPECT_ANIMATION = 29;
    private const int NAME_LIMIT = 1024;
    private const int RENDER_WIDTH_OFFSET = 1 + sizeof(long);
    private const int RENDER_HEIGHT_OFFSET = RENDER_WIDTH_OFFSET + sizeof(int);
    private const int RENDER_HEADER_SIZE = RENDER_HEIGHT_OFFSET + sizeof(int);
    private const int WIDTH_OFFSET = 1 + sizeof(float);
    private const int HEIGHT_OFFSET = WIDTH_OFFSET + sizeof(int);
    private const int REQUEST_SIZE = HEIGHT_OFFSET + sizeof(int);
    private const int SEED_OFFSET = 1 + sizeof(long);
    private const int PAUSE_OFFSET = SEED_OFFSET + sizeof(int);
    private const int ACTIVE_ID_OFFSET = PAUSE_OFFSET + 1;
    private const int GUID_SIZE = 16;
    private const int STATE_HEADER_SIZE = ACTIVE_ID_OFFSET + GUID_SIZE;

    /// <summary>
    /// Maximum encoded input bytes admitted with one simulation frame.
    /// </summary>
    public const int INPUT_BYTES_LIMIT = 64 * 1024;

    /// <summary>
    /// Maximum simultaneous previews sharing one worker generation.
    /// </summary>
    public const int PREVIEW_LIMIT = 8;

    /// <summary>
    /// Maximum encoded property data for one Inspector operation.
    /// </summary>
    public const int PROPERTY_BYTES_LIMIT = ScriptExecutionChannel.FRAME_LIMIT;

    private static readonly UTF8Encoding UTF8 = new(false, true);

    /// <summary>
    /// Sends one frame and waits for the worker to finish advancing it.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="deltaTime">
    /// The non-negative finite elapsed time in seconds.
    /// </param>
    /// <param name="input">
    /// The detached input snapshot for this frame. Empty represents a frame without input.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// Whether the hierarchy changed and the current text input request, if any.
    /// </returns>
    public async Task<(bool changed, ScriptExecutionTextInput? textInput)> AdvanceAsync(
        ScriptExecutionChannel channel,
        float deltaTime,
        ReadOnlyMemory<byte> input,
        CancellationToken cancellationToken
    ) {
        await SendFrameAsync(channel, ADVANCE, deltaTime, default, input, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(1 + ScriptExecutionTextInput.SIZE, cancellationToken).ConfigureAwait(false);
        if (response is not [ADVANCED or ADVANCED_WITH_CHANGES, ..])
        {
            throw new InvalidDataException("The script execution worker did not complete the frame.");
        }
        return (response[0] == ADVANCED_WITH_CHANGES, ScriptExecutionTextInput.Read(response.AsSpan(1)));
    }

    /// <summary>
    /// Advances a frame and reads a completed image if the worker has one available.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="identity">
    /// The generation bound to the connection by its handshake.
    /// </param>
    /// <param name="deltaTime">
    /// The finite, non-negative elapsed time in seconds.
    /// </param>
    /// <param name="size">
    /// Requested Game View dimensions in pixels within the detached image budget.
    /// </param>
    /// <param name="input">
    /// The detached input snapshot for this frame.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// Whether scene membership or hierarchy changed, an authenticated image when ready and the text input request.
    /// </returns>
    public async ValueTask<(
        bool changed,
        ScriptExecutionRenderedFrame? output,
        ScriptExecutionTextInput? textInput
    )> AdvanceWithOutputAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        float deltaTime,
        (int width, int height) size,
        ReadOnlyMemory<byte> input,
        CancellationToken cancellationToken
    ) {
        await SendFrameAsync(channel, ADVANCE_WITH_OUTPUT, deltaTime, size, input, cancellationToken).ConfigureAwait(false);
        return await ReadOutputAsync(channel, identity, size, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests a detached image of the addressed preview without ticking the simulation.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection after addressing a preview.
    /// </param>
    /// <param name="identity">
    /// The active execution generation.
    /// </param>
    /// <param name="size">
    /// Requested physical output dimensions.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels this exchange and invalidates the connection.
    /// </param>
    /// <returns>
    /// A fresh image or null when this world cannot produce output.
    /// </returns>
    public async ValueTask<ScriptExecutionRenderedFrame?> RenderPreviewAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        await SendFrameAsync(channel, RENDER_PREVIEW, 0, size, default, cancellationToken).ConfigureAwait(false);
        (
            bool changed,
            ScriptExecutionRenderedFrame? output,
            ScriptExecutionTextInput? textInput
        ) = await ReadOutputAsync(channel, identity, size, cancellationToken).ConfigureAwait(false);
        if (changed || textInput is not null)
        {
            throw new InvalidDataException("Preview rendering cannot change world state or text input.");
        }
        return output;
    }

    /// <summary>
    /// Completes a frame request with the next ready image, if any.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="output">
    /// The next ready image, or null when rendering has no completed output.
    /// </param>
    /// <param name="textInput">
    /// Current text input request, or null to release any previous control.
    /// </param>
    /// <param name="changed">
    /// Whether the Play scene hierarchy requires a new presentation snapshot.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the reply.
    /// </param>
    /// <returns>
    /// Completion after transferring the response and any image bytes.
    /// </returns>
    public async ValueTask ReplyWithOutputAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionRenderedFrame? output,
        ScriptExecutionTextInput? textInput,
        bool changed,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (output is null)
        {
            var completion = new byte[1 + (textInput is null ? 0 : ScriptExecutionTextInput.SIZE)];
            completion[0] = changed ? ADVANCED_WITH_CHANGES : ADVANCED;
            textInput?.Write(completion.AsSpan(1));
            await channel.WriteAsync(completion, cancellationToken).ConfigureAwait(false);
            return;
        }
        int bytes = ScriptExecutionRenderedFrame.GetPixelSize(output.width, output.height);
        if (output.frameNumber <= 0 || bytes == 0 || output.pixels.Length != bytes)
        {
            throw new ArgumentException("The script execution image is invalid.", nameof(output));
        }
        var header = new byte[RENDER_HEADER_SIZE + (textInput is null ? 0 : ScriptExecutionTextInput.SIZE)];
        textInput?.Write(header.AsSpan(RENDER_HEADER_SIZE));
        header[0] = changed ? RENDERED_WITH_CHANGES : RENDERED;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), output.frameNumber);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(RENDER_WIDTH_OFFSET), output.width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(RENDER_HEIGHT_OFFSET), output.height);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        for (int offset = 0; offset < bytes; offset += ScriptExecutionChannel.FRAME_LIMIT)
        {
            int count = Math.Min(bytes - offset, ScriptExecutionChannel.FRAME_LIMIT);
            await channel.WriteAsync(output.pixels.Slice(offset, count), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Requests the current scene set between simulation frames.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="journal">
    /// Matching receiver state for live checkpoints. Standalone previews omit it.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// The detached scene set, or null if the worker declined the capture.
    /// </returns>
    public async ValueTask<ScriptExecutionSceneSet?> CaptureAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        await channel.WriteAsync(new byte[] { CAPTURE }, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false);
        if (response is [CAPTURE_REJECTED])
        {
            return null;
        }
        if (response is not [CAPTURE_ACCEPTED])
        {
            throw new InvalidDataException("The script execution worker did not accept the capture request.");
        }
        ScriptExecutionSceneSet? scenes = await ScriptExecutionSceneSet.ReceiveAsync(channel, journal, cancellationToken)
            .ConfigureAwait(false);
        if (scenes is null)
        {
            throw new EndOfStreamException("The script execution worker closed during scene capture.");
        }
        ScriptExecutionWorldState? state = await ReceiveStateAsync(channel, cancellationToken).ConfigureAwait(false);
        if (state is null || state.sceneIDs.Count != scenes.scenes.Count || state.activeSceneID != scenes.activeSceneID)
        {
            throw new InvalidDataException("The captured scene identities do not match the checkpoint.");
        }
        return scenes with { capturedState = state };
    }

    /// <summary>
    /// Replaces the prepared scenes before the first frame is admitted.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the prepared candidate.
    /// </param>
    /// <param name="sceneSet">
    /// The detached scenes to restore using the candidate's frozen generation.
    /// </param>
    /// <param name="journal">
    /// The sender state established when preparing the candidate, or null for a full transfer.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// Completion after the candidate acknowledges restoration.
    /// </returns>
    public async Task RestorePreparationAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneSet sceneSet,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(sceneSet);
        await channel.WriteAsync(new byte[] { RESTORE_PREPARATION }, cancellationToken).ConfigureAwait(false);
        await sceneSet.RestoreAsync(channel, journal, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the current world state without serializing its scene graphs.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// The detached world state, or null when the world exceeds the query's scene budget.
    /// </returns>
    public async ValueTask<ScriptExecutionWorldState?> ReadStateAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        await channel.WriteAsync(new byte[] { READ_STATE }, cancellationToken).ConfigureAwait(false);
        return await ReceiveStateAsync(channel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores one isolated preview and reads its initial state before admitting any frames.
    /// </summary>
    /// <param name="channel">
    /// The published worker connection.
    /// </param>
    /// <param name="previewID">
    /// Unique identity within this generation.
    /// </param>
    /// <param name="start">
    /// A detached initial scene, optional seed and initializer.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// The initial state, or null when the worker rejected the preview.
    /// </returns>
    public async ValueTask<ScriptExecutionWorldState?> OpenPreviewAsync(
        ScriptExecutionChannel channel,
        Guid previewID,
        ScriptExecutionPreviewStart start,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(start);
        await SendPreviewAsync(channel, OPEN_PREVIEW, previewID, cancellationToken).ConfigureAwait(false);
        await start.WriteAsync(channel, cancellationToken).ConfigureAwait(false);
        return await ReceiveStateAsync(channel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Addresses the immediately following frame or query to one preview in the same exchange.
    /// </summary>
    /// <param name="channel">
    /// The published worker connection.
    /// </param>
    /// <param name="previewID">
    /// An open preview in the bound generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// Completion after sending the address.
    /// </returns>
    public ValueTask AddressPreviewAsync(
        ScriptExecutionChannel channel,
        Guid previewID,
        CancellationToken cancellationToken
    ) => SendPreviewAsync(channel, ADDRESS_PREVIEW, previewID, cancellationToken);

    /// <summary>
    /// Retires one preview and waits for its runtime resources to be released.
    /// </summary>
    /// <param name="channel">
    /// The published worker connection.
    /// </param>
    /// <param name="previewID">
    /// An open preview in the bound generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// Completion after the worker confirms disposal.
    /// </returns>
    public async ValueTask ClosePreviewAsync(
        ScriptExecutionChannel channel,
        Guid previewID,
        CancellationToken cancellationToken
    ) {
        await SendPreviewAsync(channel, CLOSE_PREVIEW, previewID, cancellationToken).ConfigureAwait(false);
        if (await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false) is not [ADVANCED])
        {
            throw new InvalidDataException("The worker did not retire the preview.");
        }
    }

    /// <summary>
    /// Encodes a stable target and a single serialized property name.
    /// </summary>
    /// <param name="target">
    /// Persistent object identity in the published scene set.
    /// </param>
    /// <param name="name">
    /// Serialized member name using at most 1024 UTF-8 bytes.
    /// </param>
    /// <returns>
    /// Validated detached property request.
    /// </returns>
    public byte[] CreatePropertyRequest(
        Guid target,
        string name
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (target == Guid.Empty || UTF8.GetByteCount(name) > NAME_LIMIT)
        {
            throw new ArgumentException("Invalid execution property address.");
        }
        var request = new byte[1 + GUID_SIZE + UTF8.GetByteCount(name)];
        request[0] = READ_PROPERTY;
        target.TryWriteBytes(request.AsSpan(1));
        UTF8.GetBytes(name, request.AsSpan(1 + GUID_SIZE));
        return request;
    }

    /// <summary>
    /// Reads a validated property request received from the controlling Editor.
    /// </summary>
    /// <param name="request">
    /// The detached payload of a property command.
    /// </param>
    /// <returns>
    /// Persistent identity and serialized member name.
    /// </returns>
    public (Guid target, string name) DecodePropertyRequest(ReadOnlyMemory<byte> request)
    {
        if (request.Length <= 1 + GUID_SIZE || request.Length > 1 + GUID_SIZE + NAME_LIMIT || request.Span[0] != READ_PROPERTY)
        {
            throw new InvalidDataException("Invalid property request length or marker.");
        }
        var target = new Guid(request.Span.Slice(1, GUID_SIZE));
        string name = UTF8.GetString(request.Span[(1 + GUID_SIZE)..]);
        if (target == Guid.Empty || string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidDataException("Invalid execution property address.");
        }
        return (target, name);
    }

    /// <summary>
    /// Reads a bounded JSON value without advancing the active world.
    /// </summary>
    /// <param name="channel">
    /// Authenticated worker channel.
    /// </param>
    /// <param name="request">
    /// Encoded property request from the session owner.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the frame exchange.
    /// </param>
    /// <returns>
    /// Detached JSON, or null for an unavailable property.
    /// </returns>
    public async ValueTask<string?> ReadPropertyAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> request,
        CancellationToken cancellationToken
    ) {
        _ = DecodePropertyRequest(request);
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (response is [PROPERTY_UNAVAILABLE])
        {
            return null;
        }
        if (response is not [PROPERTY, _, ..])
        {
            throw new InvalidDataException("Invalid execution property reply.");
        }
        return UTF8.GetString(response.AsSpan(1));
    }

    /// <summary>
    /// Completes an execution property read.
    /// </summary>
    /// <param name="channel">
    /// Authenticated Editor channel.
    /// </param>
    /// <param name="json">
    /// Serialized property, or null when unavailable.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the frame exchange.
    /// </param>
    /// <returns>
    /// Completion of the bounded reply.
    /// </returns>
    public ValueTask ReplyToPropertyAsync(
        ScriptExecutionChannel channel,
        string? json,
        CancellationToken cancellationToken
    ) {
        if (string.IsNullOrEmpty(json) || UTF8.GetByteCount(json) >= ScriptExecutionChannel.FRAME_LIMIT)
        {
            return channel.WriteAsync(new byte[] { PROPERTY_UNAVAILABLE }, cancellationToken);
        }
        var response = new byte[1 + UTF8.GetByteCount(json)];
        response[0] = PROPERTY;
        UTF8.GetBytes(json, response.AsSpan(1));
        return channel.WriteAsync(response, cancellationToken);
    }

    /// <summary>
    /// Reads a persistent object's properties or applies a nonempty set of serialized changes between Play frames.
    /// </summary>
    /// <param name="channel">
    /// The published worker's connection.
    /// </param>
    /// <param name="target">
    /// Persistent identity in the worker scene.
    /// </param>
    /// <param name="changes">
    /// A single bounded property payload, or empty to read.
    /// </param>
    /// <param name="control">
    /// The ordered operation owner for this worker generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the connection on an interrupted exchange.
    /// </param>
    /// <returns>
    /// Detached snapshots on read, empty memory on successful write, or null for a rejection.
    /// </returns>
    public async ValueTask<ReadOnlyMemory<byte>?> InspectObjectAsync(
        ScriptExecutionChannel channel,
        Guid target,
        ReadOnlyMemory<byte> changes,
        ScriptExecutionControl control,
        CancellationToken cancellationToken
    ) {
        if (target == Guid.Empty || changes.Length > ScriptExecutionChannel.FRAME_LIMIT)
        {
            throw new ArgumentException("A live object and a bounded property payload are required.");
        }
        ArgumentNullException.ThrowIfNull(control);
        var request = new byte[1 + ScriptExecutionControl.STAMP_SIZE + GUID_SIZE];
        request[0] = changes.IsEmpty ? INSPECT_OBJECT : EDIT_OBJECT;
        control.Issue(request.AsSpan(1));
        target.TryWriteBytes(request.AsSpan(1 + ScriptExecutionControl.STAMP_SIZE));
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        if (!changes.IsEmpty)
        {
            await channel.WriteAsync(changes, cancellationToken).ConfigureAwait(false);
        }
        byte[]? response = await channel.ReadAsync(1 + sizeof(long), cancellationToken).ConfigureAwait(false);
        if (response is not { Length: 1 + sizeof(long) } || BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(1)) != control.sequence)
        {
            throw new InvalidDataException("The Inspector receipt is missing or out of order.");
        }
        if (response[0] == PROPERTY_UNAVAILABLE)
        {
            return null;
        }
        if (response[0] != PROPERTY)
        {
            throw new InvalidDataException("Invalid object property response.");
        }
        if (!changes.IsEmpty)
        {
            return ReadOnlyMemory<byte>.Empty;
        }
        return await channel.ReadAsync(cancellationToken).ConfigureAwait(false)
               ?? throw new EndOfStreamException("The worker closed before sending object properties.");
    }

    /// <summary>
    /// Exchanges one opaque Animation controller query with the worker between frames.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the worker.
    /// </param>
    /// <param name="query">
    /// The bounded serialized query owned by the Animation adapters.
    /// </param>
    /// <param name="control">
    /// The ordered operation owner for this worker generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the connection on an interrupted exchange.
    /// </param>
    /// <returns>
    /// The detached serialized observation, or null for a rejection.
    /// </returns>
    public async ValueTask<ReadOnlyMemory<byte>?> InspectAnimationAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> query,
        ScriptExecutionControl control,
        CancellationToken cancellationToken
    ) {
        if (query.IsEmpty || query.Length > PROPERTY_BYTES_LIMIT)
        {
            throw new ArgumentException("A bounded Animation query is required.", nameof(query));
        }
        ArgumentNullException.ThrowIfNull(control);
        var request = new byte[1 + ScriptExecutionControl.STAMP_SIZE];
        request[0] = INSPECT_ANIMATION;
        control.Issue(request.AsSpan(1));
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        await channel.WriteAsync(query, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(1 + sizeof(long), cancellationToken).ConfigureAwait(false);
        if (response is not { Length: 1 + sizeof(long) } || BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(1)) != control.sequence)
        {
            throw new InvalidDataException("The Animation inspection receipt is missing or out of order.");
        }
        if (response[0] == PROPERTY_UNAVAILABLE)
        {
            return null;
        }
        if (response[0] != PROPERTY)
        {
            throw new InvalidDataException("Invalid Animation inspection response.");
        }
        return await channel.ReadAsync(PROPERTY_BYTES_LIMIT, cancellationToken).ConfigureAwait(false)
               ?? throw new EndOfStreamException("The worker closed before sending the Animation observation.");
    }

    /// <summary>
    /// Replies to an inspection request with a detached snapshot, write receipt or rejection.
    /// </summary>
    /// <param name="channel">
    /// The worker connection that received the request.
    /// </param>
    /// <param name="result">
    /// Property bytes for a read, empty memory for a committed write, or null for rejection.
    /// </param>
    /// <param name="control">
    /// The ordered operation owner for this worker generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the response.
    /// </param>
    /// <returns>
    /// Completion after writing the receipt and any requested property data.
    /// </returns>
    public async ValueTask ReplyToInspectionAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte>? result,
        ScriptExecutionControl control,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(control);
        var response = new byte[1 + sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(response.AsSpan(1), control.sequence);
        if (result is not { } data || data.Length > ScriptExecutionChannel.FRAME_LIMIT)
        {
            response[0] = PROPERTY_UNAVAILABLE;
            await channel.WriteAsync(response, cancellationToken).ConfigureAwait(false);
            return;
        }
        response[0] = PROPERTY;
        await channel.WriteAsync(response, cancellationToken).ConfigureAwait(false);
        if (!data.IsEmpty)
        {
            await channel.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Receives the next world command.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels reception.
    /// </param>
    /// <returns>
    /// The command, elapsed time, detached input and requested output size. Null indicates the Editor closed the connection.
    /// </returns>
    public async ValueTask<(
        ScriptExecutionWorldCommand command,
        float deltaTime,
        ReadOnlyMemory<byte> input,
        (int width, int height) size
    )?> ReceiveAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[]? request = await channel.ReadAsync(REQUEST_SIZE + INPUT_BYTES_LIMIT, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return null;
        }
        if (request.Length == ScriptExecutionControl.HEADER_SIZE && request[0] == ScriptExecutionControl.COMMAND)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(46));
            if (length is < 0 or > INPUT_BYTES_LIMIT)
            {
                throw new InvalidDataException("The Play sample exceeds its input budget.");
            }
            if (length > 0)
            {
                int offset = request.Length;
                Array.Resize(ref request, offset + length);
                await channel.ReadFrameIntoAsync(request.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            }
            return (ScriptExecutionWorldCommand.Control, 0, request, default);
        }
        if (request is [CAPTURE])
        {
            return (ScriptExecutionWorldCommand.Capture, 0, default, default);
        }
        if (request is [RESTORE_PREPARATION])
        {
            return (ScriptExecutionWorldCommand.RestorePreparation, 0, default, default);
        }
        if (request is [READ_STATE])
        {
            return (ScriptExecutionWorldCommand.ReadState, 0, default, default);
        }
        if (request is [READ_PROPERTY, ..])
        {
            return (ScriptExecutionWorldCommand.ReadProperty, 0, request, default);
        }
        if (request.Length == 1 + ScriptExecutionControl.STAMP_SIZE + GUID_SIZE && request[0] is INSPECT_OBJECT or EDIT_OBJECT)
        {
            if (new Guid(request.AsSpan(1 + ScriptExecutionControl.STAMP_SIZE)) == Guid.Empty)
            {
                throw new InvalidDataException("An inspection target must have a persistent identity.");
            }
            ReadOnlyMemory<byte> inspection = request.AsMemory(1);
            if (request[0] == EDIT_OBJECT)
            {
                byte[] changes = await channel.ReadAsync(cancellationToken).ConfigureAwait(false)
                                 ?? throw new EndOfStreamException("Missing object property changes.");
                var combined = new byte[inspection.Length + changes.Length];
                inspection.CopyTo(combined);
                changes.CopyTo(combined, inspection.Length);
                inspection = combined;
            }
            return (ScriptExecutionWorldCommand.InspectObject, 0, inspection, default);
        }
        if (request.Length == 1 + ScriptExecutionControl.STAMP_SIZE && request[0] == INSPECT_ANIMATION)
        {
            byte[] query = await channel.ReadAsync(PROPERTY_BYTES_LIMIT, cancellationToken).ConfigureAwait(false)
                           ?? throw new EndOfStreamException("Missing Animation query.");
            var combined = new byte[ScriptExecutionControl.STAMP_SIZE + query.Length];
            request.AsSpan(1).CopyTo(combined);
            query.CopyTo(combined, ScriptExecutionControl.STAMP_SIZE);
            return (ScriptExecutionWorldCommand.InspectAnimation, 0, combined, default);
        }
        if (request.Length == 1 + GUID_SIZE && request[0] is OPEN_PREVIEW or ADDRESS_PREVIEW or CLOSE_PREVIEW)
        {
            if (new Guid(request.AsSpan(1)) == Guid.Empty)
            {
                throw new InvalidDataException("A preview requires a nonempty world identity.");
            }
            ScriptExecutionWorldCommand operation = request[0] switch
            {
                OPEN_PREVIEW => ScriptExecutionWorldCommand.OpenPreview,
                CLOSE_PREVIEW => ScriptExecutionWorldCommand.ClosePreview,
                _ => ScriptExecutionWorldCommand.AddressPreview
            };
            return (operation, 0, request.AsMemory(1), default);
        }
        if (request.Length < REQUEST_SIZE || request[0] is not (ADVANCE or ADVANCE_WITH_OUTPUT or RENDER_PREVIEW))
        {
            throw new InvalidDataException("The script execution worker expected a frame request.");
        }
        float deltaTime = BinaryPrimitives.ReadSingleLittleEndian(request.AsSpan(1));
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new InvalidDataException("The script execution frame has an invalid elapsed time.");
        }
        ScriptExecutionWorldCommand command = request[0] switch
        {
            ADVANCE => ScriptExecutionWorldCommand.Advance,
            ADVANCE_WITH_OUTPUT => ScriptExecutionWorldCommand.AdvanceWithOutput,
            _ => ScriptExecutionWorldCommand.RenderPreview
        };
        if (command == ScriptExecutionWorldCommand.RenderPreview && (request.Length != REQUEST_SIZE || deltaTime != 0))
        {
            throw new InvalidDataException("Preview rendering cannot advance simulation or carry input.");
        }
        int width = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(WIDTH_OFFSET));
        int height = BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(HEIGHT_OFFSET));
        if (command != ScriptExecutionWorldCommand.Advance
            ? ScriptExecutionRenderedFrame.GetPixelSize(width, height) == 0
            : width != 0 || height != 0
        ) {
            throw new InvalidDataException("Invalid output dimensions for the requested frame.");
        }
        ReadOnlyMemory<byte> input = request.Length == REQUEST_SIZE ? default : request.AsMemory(REQUEST_SIZE);
        return (command, deltaTime, input, (width, height));
    }

    /// <summary>
    /// Sends a detached scene set or a capture rejection between simulation frames.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="sceneSet">
    /// The result of the owner-thread capture, or null when the worker declined it.
    /// </param>
    /// <param name="journal">
    /// Matching sender state for live checkpoints. Retain immutable bytes until the next capture.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the reply.
    /// </param>
    /// <returns>
    /// Completion after sending the reply.
    /// </returns>
    public async ValueTask ReplyToCaptureAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneSet? sceneSet,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte response = sceneSet is null ? CAPTURE_REJECTED : CAPTURE_ACCEPTED;
        await channel.WriteAsync(new byte[] { response }, cancellationToken).ConfigureAwait(false);
        if (sceneSet is not null)
        {
            Guid revision = await sceneSet.WriteAsync(channel, journal, cancellationToken).ConfigureAwait(false);
            await ReplyToStateAsync(channel, sceneSet.capturedState, cancellationToken).ConfigureAwait(false);
            journal?.Commit(revision, sceneSet.scenes);
        }
    }

    /// <summary>
    /// Returns the detached scene identities and simulation state at the current frame boundary.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="state">
    /// The world state captured by the runtime owner, or null when it exceeds the query's scene budget.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the reply.
    /// </param>
    /// <returns>
    /// Completion after the reply is sent.
    /// </returns>
    public ValueTask ReplyToStateAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionWorldState? state,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (state is null)
        {
            return channel.WriteAsync(new byte[] { STATE_UNAVAILABLE }, cancellationToken);
        }
        ValidateState(state);
        var response = new byte[STATE_HEADER_SIZE + state.sceneIDs.Count * GUID_SIZE];
        response[0] = STATE;
        BinaryPrimitives.WriteInt64LittleEndian(response.AsSpan(1), state.frameCount);
        BinaryPrimitives.WriteInt32LittleEndian(response.AsSpan(SEED_OFFSET), state.randomSeed);
        response[PAUSE_OFFSET] = state.isPaused ? (byte)1 : (byte)0;
        _ = (state.activeSceneID ?? Guid.Empty).TryWriteBytes(response.AsSpan(ACTIVE_ID_OFFSET, GUID_SIZE));
        for (int index = 0; index < state.sceneIDs.Count; index++)
        {
            _ = state.sceneIDs[index].TryWriteBytes(response.AsSpan(STATE_HEADER_SIZE + index * GUID_SIZE, GUID_SIZE));
        }
        return channel.WriteAsync(response, cancellationToken);
    }

    /// <summary>
    /// Acknowledges completion of an admitted simulation frame.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection to the launching Editor.
    /// </param>
    /// <param name="changed">
    /// Whether the Play scene hierarchy requires a new presentation snapshot.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels acknowledgement.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement is sent.
    /// </returns>
    public ValueTask AcknowledgeAsync(
        ScriptExecutionChannel channel,
        bool changed,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        return ReplyWithOutputAsync(channel, null, null, changed, cancellationToken);
    }

    private static ValueTask SendPreviewAsync(
        ScriptExecutionChannel channel,
        byte operation,
        Guid previewID,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentOutOfRangeException.ThrowIfEqual(previewID, Guid.Empty);
        var request = new byte[1 + GUID_SIZE];
        request[0] = operation;
        _ = previewID.TryWriteBytes(request.AsSpan(1));
        return channel.WriteAsync(request, cancellationToken);
    }

    private static async ValueTask<ScriptExecutionWorldState?> ReceiveStateAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        byte[]? response = await channel.ReadAsync(
            STATE_HEADER_SIZE + ScriptExecutionSceneSet.SCENE_LIMIT * GUID_SIZE,
            cancellationToken
        ).ConfigureAwait(false);
        if (response is [STATE_UNAVAILABLE])
        {
            return null;
        }
        if (response is null || response.Length < STATE_HEADER_SIZE || response[0] != STATE
            || response[PAUSE_OFFSET] > 1 || (response.Length - STATE_HEADER_SIZE) % GUID_SIZE != 0
        ) {
            throw new InvalidDataException("The script execution worker returned an invalid world state.");
        }
        long frameCount = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(1));
        int seed = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(SEED_OFFSET));
        var active = new Guid(response.AsSpan(ACTIVE_ID_OFFSET, GUID_SIZE));
        var scenes = new Guid[(response.Length - STATE_HEADER_SIZE) / GUID_SIZE];
        for (int index = 0; index < scenes.Length; index++)
        {
            scenes[index] = new Guid(response.AsSpan(STATE_HEADER_SIZE + index * GUID_SIZE, GUID_SIZE));
        }
        var state = new ScriptExecutionWorldState(
            frameCount,
            seed,
            response[PAUSE_OFFSET] == 1,
            active == Guid.Empty ? null : active,
            Array.AsReadOnly(scenes)
        );
        ValidateState(state);
        return state;
    }

    private static async ValueTask<(
        bool changed,
        ScriptExecutionRenderedFrame? output,
        ScriptExecutionTextInput? textInput
    )> ReadOutputAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        byte[]? response = await channel.ReadAsync(RENDER_HEADER_SIZE + ScriptExecutionTextInput.SIZE, cancellationToken)
            .ConfigureAwait(false);
        if (response is [ADVANCED or ADVANCED_WITH_CHANGES, ..])
        {
            return (response[0] == ADVANCED_WITH_CHANGES, null, ScriptExecutionTextInput.Read(response.AsSpan(1)));
        }
        if (response is null || response.Length < RENDER_HEADER_SIZE
            || response[0] is not (RENDERED or RENDERED_WITH_CHANGES)
        ) {
            throw new InvalidDataException("The script execution worker did not complete the rendered frame.");
        }
        ScriptExecutionTextInput? textInput = ScriptExecutionTextInput.Read(response.AsSpan(RENDER_HEADER_SIZE));
        long frameNumber = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(1));
        int width = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(RENDER_WIDTH_OFFSET));
        int height = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(RENDER_HEIGHT_OFFSET));
        int bytes = ScriptExecutionRenderedFrame.GetPixelSize(width, height);
        if (frameNumber <= 0 || bytes == 0 || size != (width, height))
        {
            throw new InvalidDataException("The script execution image metadata is invalid.");
        }
        byte[] pixels = GC.AllocateUninitializedArray<byte>(bytes);
        for (int offset = 0; offset < bytes; offset += ScriptExecutionChannel.FRAME_LIMIT)
        {
            int count = Math.Min(bytes - offset, ScriptExecutionChannel.FRAME_LIMIT);
            await channel.ReadFrameIntoAsync(pixels.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
        var image = new ScriptExecutionRenderedFrame(identity, frameNumber, width, height, pixels);
        return (response[0] == RENDERED_WITH_CHANGES, image, textInput);
    }

    private static ValueTask SendFrameAsync(
        ScriptExecutionChannel channel,
        byte command,
        float deltaTime,
        (int width, int height) size,
        ReadOnlyMemory<byte> input,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        if (input.Length > INPUT_BYTES_LIMIT)
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }
        if (command != ADVANCE && ScriptExecutionRenderedFrame.GetPixelSize(size.width, size.height) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }
        var request = new byte[REQUEST_SIZE + input.Length];
        request[0] = command;
        BinaryPrimitives.WriteSingleLittleEndian(request.AsSpan(1), deltaTime);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(WIDTH_OFFSET), size.width);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(HEIGHT_OFFSET), size.height);
        input.CopyTo(request.AsMemory(REQUEST_SIZE));
        return channel.WriteAsync(request, cancellationToken);
    }

    private static void ValidateState(ScriptExecutionWorldState state)
    {
        if (state.frameCount < 0 || state.sceneIDs.Count > ScriptExecutionSceneSet.SCENE_LIMIT)
        {
            throw new InvalidDataException("The script execution world state exceeds its budget.");
        }
        bool activeFound = state.activeSceneID is null;
        var encountered = new HashSet<Guid>();
        foreach (Guid scene in state.sceneIDs)
        {
            if (scene == Guid.Empty || !encountered.Add(scene))
            {
                throw new InvalidDataException("The script execution world state contains invalid scene identities.");
            }
            activeFound |= scene == state.activeSceneID;
        }
        if (!activeFound)
        {
            throw new InvalidDataException("The script execution world state is missing its active scene.");
        }
    }
}
