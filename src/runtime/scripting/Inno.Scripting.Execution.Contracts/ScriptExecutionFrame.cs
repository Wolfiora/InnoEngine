using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Exchanges frame and preparation commands over an authenticated execution channel.
/// </summary>
public static class ScriptExecutionFrame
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
    private const int RENDER_WIDTH_OFFSET = 1 + sizeof(long);
    private const int RENDER_HEIGHT_OFFSET = RENDER_WIDTH_OFFSET + sizeof(int);
    private const int RENDER_HEADER_SIZE = RENDER_HEIGHT_OFFSET + sizeof(int);
    private const int REQUEST_SIZE = 1 + sizeof(float);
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
    /// Completion after the worker acknowledges the frame.
    /// </returns>
    public static async Task AdvanceAsync(
        ScriptExecutionChannel channel,
        float deltaTime,
        ReadOnlyMemory<byte> input,
        CancellationToken cancellationToken
    ) {
        await SendFrameAsync(channel, ADVANCE, deltaTime, input, cancellationToken).ConfigureAwait(false);
        if (await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false) is not [ADVANCED])
        {
            throw new InvalidDataException("The script execution worker did not complete the frame.");
        }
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
    /// <param name="input">
    /// The detached input snapshot for this frame.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// An image belonging to the authenticated generation, or null when no output is ready.
    /// </returns>
    public static async ValueTask<ScriptExecutionRenderedFrame?> AdvanceWithOutputAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        float deltaTime,
        ReadOnlyMemory<byte> input,
        CancellationToken cancellationToken
    ) {
        await SendFrameAsync(channel, ADVANCE_WITH_OUTPUT, deltaTime, input, cancellationToken).ConfigureAwait(false);
        byte[]? response = await channel.ReadAsync(RENDER_HEADER_SIZE, cancellationToken).ConfigureAwait(false);
        if (response is [ADVANCED])
        {
            return null;
        }
        if (response is null || response.Length != RENDER_HEADER_SIZE || response[0] != RENDERED)
        {
            throw new InvalidDataException("The script execution worker did not complete the rendered frame.");
        }
        long frameNumber = BinaryPrimitives.ReadInt64LittleEndian(response.AsSpan(1));
        int width = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(RENDER_WIDTH_OFFSET));
        int height = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(RENDER_HEIGHT_OFFSET));
        int bytes = ScriptExecutionRenderedFrame.GetPixelSize(width, height);
        if (frameNumber <= 0 || bytes == 0)
        {
            throw new InvalidDataException("The script execution image metadata is invalid.");
        }
        byte[] pixels = GC.AllocateUninitializedArray<byte>(bytes);
        await channel.ReadFrameIntoAsync(pixels, cancellationToken).ConfigureAwait(false);
        return new ScriptExecutionRenderedFrame(identity, frameNumber, width, height, pixels);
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
    /// <param name="cancellationToken">
    /// Cancels the reply.
    /// </param>
    /// <returns>
    /// Completion after transferring the response and any image bytes.
    /// </returns>
    public static async ValueTask ReplyWithOutputAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionRenderedFrame? output,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (output is null)
        {
            await AcknowledgeAsync(channel, cancellationToken).ConfigureAwait(false);
            return;
        }
        int bytes = ScriptExecutionRenderedFrame.GetPixelSize(output.width, output.height);
        if (output.frameNumber <= 0 || bytes == 0 || output.pixels.Length != bytes)
        {
            throw new ArgumentException("The script execution image is invalid.", nameof(output));
        }
        var header = new byte[RENDER_HEADER_SIZE];
        header[0] = RENDERED;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), output.frameNumber);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(RENDER_WIDTH_OFFSET), output.width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(RENDER_HEIGHT_OFFSET), output.height);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await channel.WriteAsync(output.pixels, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests the current scene set between simulation frames.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection of the published worker.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// The detached scene set, or null if the worker declined the capture.
    /// </returns>
    public static async ValueTask<ScriptExecutionSceneSet?> CaptureAsync(
        ScriptExecutionChannel channel,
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
        ScriptExecutionSceneSet? scenes = await ScriptExecutionSceneSet.ReceiveAsync(channel, cancellationToken).ConfigureAwait(false);
        return scenes ?? throw new EndOfStreamException("The script execution worker closed during scene capture.");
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
    /// <param name="cancellationToken">
    /// Cancels the exchange. A canceled exchange cannot be retried on the same channel.
    /// </param>
    /// <returns>
    /// Completion after the candidate acknowledges restoration.
    /// </returns>
    public static async Task RestorePreparationAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneSet sceneSet,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(sceneSet);
        await channel.WriteAsync(new byte[] { RESTORE_PREPARATION }, cancellationToken).ConfigureAwait(false);
        await sceneSet.RestoreAsync(channel, cancellationToken).ConfigureAwait(false);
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
    public static async ValueTask<ScriptExecutionWorldState?> ReadStateAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        await channel.WriteAsync(new byte[] { READ_STATE }, cancellationToken).ConfigureAwait(false);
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
    /// The command, elapsed time and detached input snapshot. Null indicates the Editor closed the connection.
    /// </returns>
    public static async ValueTask<(ScriptExecutionWorldCommand command, float deltaTime, ReadOnlyMemory<byte> input)?> ReceiveAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[]? request = await channel.ReadAsync(REQUEST_SIZE + INPUT_BYTES_LIMIT, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            return null;
        }
        if (request is [CAPTURE])
        {
            return (ScriptExecutionWorldCommand.Capture, 0, default);
        }
        if (request is [RESTORE_PREPARATION])
        {
            return (ScriptExecutionWorldCommand.RestorePreparation, 0, default);
        }
        if (request is [READ_STATE])
        {
            return (ScriptExecutionWorldCommand.ReadState, 0, default);
        }
        if (request.Length < REQUEST_SIZE || request[0] is not (ADVANCE or ADVANCE_WITH_OUTPUT))
        {
            throw new InvalidDataException("The script execution worker expected a frame request.");
        }
        float deltaTime = BinaryPrimitives.ReadSingleLittleEndian(request.AsSpan(1));
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new InvalidDataException("The script execution frame has an invalid elapsed time.");
        }
        ScriptExecutionWorldCommand command = request[0] == ADVANCE
                                              ? ScriptExecutionWorldCommand.Advance
                                              : ScriptExecutionWorldCommand.AdvanceWithOutput;
        return (command, deltaTime, request.Length == REQUEST_SIZE ? default : request.AsMemory(REQUEST_SIZE));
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
    /// <param name="cancellationToken">
    /// Cancels the reply.
    /// </param>
    /// <returns>
    /// Completion after sending the reply.
    /// </returns>
    public static async ValueTask ReplyToCaptureAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneSet? sceneSet,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte response = sceneSet is null ? CAPTURE_REJECTED : CAPTURE_ACCEPTED;
        await channel.WriteAsync(new byte[] { response }, cancellationToken).ConfigureAwait(false);
        if (sceneSet is not null)
        {
            await sceneSet.WriteAsync(channel, cancellationToken).ConfigureAwait(false);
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
    public static ValueTask ReplyToStateAsync(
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
    /// <param name="cancellationToken">
    /// Cancels acknowledgement.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement is sent.
    /// </returns>
    public static ValueTask AcknowledgeAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.WriteAsync(new byte[] { ADVANCED }, cancellationToken);
    }

    private static ValueTask SendFrameAsync(
        ScriptExecutionChannel channel,
        byte command,
        float deltaTime,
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
        var request = new byte[REQUEST_SIZE + input.Length];
        request[0] = command;
        BinaryPrimitives.WriteSingleLittleEndian(request.AsSpan(1), deltaTime);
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
