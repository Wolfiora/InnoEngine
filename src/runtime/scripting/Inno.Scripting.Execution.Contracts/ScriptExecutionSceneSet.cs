using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Transfers an ordered, detached runtime scene set between execution owners.
/// </summary>
/// <param name="activeSceneID">
/// The persistent identity of the active scene, or null to select the default.
/// </param>
/// <param name="scenes">
/// The frozen serialized scene payloads in load order.
/// </param>
public sealed record ScriptExecutionSceneSet(
    Guid? activeSceneID,
    IReadOnlyList<ReadOnlyMemory<byte>> scenes
) {
    private const byte RESTORE_SCENES = 3;
    private const byte SCENES_RESTORED = 4;
    private const int ID_SIZE = 16;
    private const int STATE_LENGTH_OFFSET = 1 + ID_SIZE + sizeof(int);
    private const int SEED_FLAG_OFFSET = STATE_LENGTH_OFFSET + sizeof(int);
    private const int SEED_OFFSET = SEED_FLAG_OFFSET + 1;
    private const int WIDTH_OFFSET = SEED_OFFSET + sizeof(int);
    private const int HEIGHT_OFFSET = WIDTH_OFFSET + sizeof(int);
    private const int HEADER_SIZE = HEIGHT_OFFSET + sizeof(int);
    private const int SIMULATION_STATE_LIMIT = 256;
    private const int CHUNK_SIZE = 256 * 1024;

    /// <summary>
    /// Maximum number of scenes in one transfer.
    /// </summary>
    public const int SCENE_LIMIT = 256;

    /// <summary>
    /// Maximum combined encoded payload size in one transfer.
    /// </summary>
    public const int SCENE_BYTES_LIMIT = 64 * 1024 * 1024;

    /// <summary>
    /// Gets the optional seed for a fresh world. A live checkpoint carries its own random stream state.
    /// </summary>
    public int? randomSeed { get; init; }

    /// <summary>
    /// Gets the bounded simulation state carried by a live checkpoint. Authored scene sets carry no simulation state.
    /// </summary>
    public ReadOnlyMemory<byte> simulationState { get; init; }

    /// <summary>
    /// Gets the last requested output extent so the candidate can prepare its device before publication.
    /// </summary>
    public (int width, int height)? outputSize { get; init; }

    /// <summary>
    /// Sends the scene set and requires a candidate restoration acknowledgement.
    /// </summary>
    /// <param name="channel">
    /// The authenticated candidate connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels candidate preparation.
    /// </param>
    /// <returns>
    /// Completion after the candidate has restored the scene set.
    /// </returns>
    public async Task RestoreAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        await WriteAsync(channel, cancellationToken).ConfigureAwait(false);
        if (await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false) is not [SCENES_RESTORED])
        {
            throw new InvalidDataException("The script execution worker did not restore the scene set.");
        }
    }

    /// <summary>
    /// Reads a single optional scene set and validates its size before allocating the payloads.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection transferring the scene payload.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels reception.
    /// </param>
    /// <returns>
    /// The ordered scene set, or null when the peer closed before transferring a set.
    /// </returns>
    public static async ValueTask<ScriptExecutionSceneSet?> ReceiveAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[]? header = await channel.ReadAsync(
            HEADER_SIZE + SCENE_LIMIT * sizeof(int) + SIMULATION_STATE_LIMIT,
            cancellationToken
        ).ConfigureAwait(false);
        if (header is null)
        {
            return null;
        }
        if (header.Length < HEADER_SIZE || header[0] != RESTORE_SCENES)
        {
            throw new InvalidDataException("The script execution worker expected a scene set request.");
        }
        int count = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1 + ID_SIZE));
        int stateLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(STATE_LENGTH_OFFSET));
        byte hasSeed = header[SEED_FLAG_OFFSET];
        int seed = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(SEED_OFFSET));
        int width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(WIDTH_OFFSET));
        int height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(HEIGHT_OFFSET));
        var active = new Guid(header.AsSpan(1, ID_SIZE));
        if (count is < 0 or > SCENE_LIMIT || stateLength is < 0 or > SIMULATION_STATE_LIMIT
            || header.Length != HEADER_SIZE + count * sizeof(int) + stateLength
            || count == 0 && active != Guid.Empty
            || hasSeed > 1 || hasSeed == 0 && seed != 0 || hasSeed == 1 && stateLength != 0
            || (width != 0 || height != 0) && ScriptExecutionRenderedFrame.GetPixelSize(width, height) == 0
        ) {
            throw new InvalidDataException("The script execution scene set has an invalid header.");
        }

        var lengths = new int[count];
        int remaining = SCENE_BYTES_LIMIT;
        for (int index = 0; index < count; index++)
        {
            lengths[index] = RequirePayloadLength(
                BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(HEADER_SIZE + index * sizeof(int))),
                remaining
            );
            remaining -= lengths[index];
        }

        var scenes = new ReadOnlyMemory<byte>[count];
        for (int index = 0; index < count; index++)
        {
            byte[] scene = GC.AllocateUninitializedArray<byte>(lengths[index]);
            Memory<byte> pending = scene;
            while (!pending.IsEmpty)
            {
                int length = Math.Min(pending.Length, CHUNK_SIZE);
                await channel.ReadFrameIntoAsync(pending[..length], cancellationToken).ConfigureAwait(false);
                pending = pending[length..];
            }
            scenes[index] = scene;
        }
        return new ScriptExecutionSceneSet(active == Guid.Empty ? null : active, scenes)
        {
            randomSeed = hasSeed == 1 ? seed : null,
            outputSize = width == 0 ? null : (width, height),
            simulationState = header.AsMemory(header.Length - stateLength, stateLength)
        };
    }

    /// <summary>
    /// Confirms that the worker has restored the scene set.
    /// </summary>
    /// <param name="channel">
    /// The authenticated candidate connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels acknowledgement.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement was sent.
    /// </returns>
    public static ValueTask AcknowledgeAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        return channel.WriteAsync(new byte[] { SCENES_RESTORED }, cancellationToken);
    }

    internal async ValueTask WriteAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(scenes);
        if (scenes.Count > SCENE_LIMIT || simulationState.Length > SIMULATION_STATE_LIMIT
            || activeSceneID == Guid.Empty || scenes.Count == 0 && activeSceneID is not null
            || randomSeed.HasValue && !simulationState.IsEmpty
            || outputSize is { } size && ScriptExecutionRenderedFrame.GetPixelSize(size.width, size.height) == 0
        ) {
            throw new InvalidDataException("The script execution scene set has an invalid header.");
        }

        var header = new byte[HEADER_SIZE + scenes.Count * sizeof(int) + simulationState.Length];
        header[0] = RESTORE_SCENES;
        _ = (activeSceneID ?? Guid.Empty).TryWriteBytes(header.AsSpan(1, ID_SIZE));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + ID_SIZE), scenes.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(STATE_LENGTH_OFFSET), simulationState.Length);
        if (outputSize is { } extent)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(WIDTH_OFFSET), extent.width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HEIGHT_OFFSET), extent.height);
        }
        if (randomSeed is int seed)
        {
            header[SEED_FLAG_OFFSET] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(SEED_OFFSET), seed);
        }
        int remaining = SCENE_BYTES_LIMIT;
        for (int index = 0; index < scenes.Count; index++)
        {
            int length = RequirePayloadLength(scenes[index].Length, remaining);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HEADER_SIZE + index * sizeof(int)), length);
            remaining -= length;
        }
        simulationState.CopyTo(header.AsMemory(header.Length - simulationState.Length));

        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        foreach (ReadOnlyMemory<byte> scene in scenes)
        {
            ReadOnlyMemory<byte> pending = scene;
            while (!pending.IsEmpty)
            {
                int length = Math.Min(pending.Length, CHUNK_SIZE);
                await channel.WriteAsync(pending[..length], cancellationToken).ConfigureAwait(false);
                pending = pending[length..];
            }
        }
    }

    private static int RequirePayloadLength(
        int length,
        int remaining
    ) => length > 0 && length <= remaining
         ? length
         : throw new InvalidDataException("The script execution scene set exceeds its payload budget.");
}
