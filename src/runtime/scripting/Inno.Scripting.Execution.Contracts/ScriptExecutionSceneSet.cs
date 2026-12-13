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
    private const int BASE_OFFSET = HEIGHT_OFFSET + sizeof(int);
    private const int REVISION_OFFSET = BASE_OFFSET + ID_SIZE;
    private const int ANIMATION_OFFSET = REVISION_OFFSET + ID_SIZE;
    private const int INPUT_OFFSET = ANIMATION_OFFSET + sizeof(int);
    private const int HEADER_SIZE = INPUT_OFFSET + sizeof(int);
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
    /// Maximum size of a detached session playback snapshot in bytes.
    /// </summary>
    public const int ANIMATION_BYTES_LIMIT = 1024 * 1024;

    /// <summary>
    /// Gets the ordered scene identities and clock read at capture. Restoration uses the serialized scenes.
    /// </summary>
    public ScriptExecutionWorldState? capturedState { get; init; }

    /// <summary>
    /// Gets the optional seed for a fresh world. A live checkpoint carries its own random stream state.
    /// </summary>
    public int? randomSeed { get; init; }

    /// <summary>
    /// Prepares an audio-only worker without restoring or advancing gameplay scenes.
    /// </summary>
    public bool audioOnly { get; init; }

    /// <summary>
    /// Gets the bounded simulation state carried by a live checkpoint. Authored scene sets carry no simulation state.
    /// </summary>
    public ReadOnlyMemory<byte> simulationState { get; init; }

    /// <summary>
    /// Gets the independent Animation snapshot to rebind after restoring Scene targets.
    /// </summary>
    public ReadOnlyMemory<byte> animationState { get; init; }

    /// <summary>
    /// Gets the last sampled input. Only held controls carry over to the next frame.
    /// </summary>
    public ReadOnlyMemory<byte> inputState { get; init; }

    /// <summary>
    /// Gets the native viewport extent the candidate must present before acknowledging restoration.
    /// Hidden and offscreen worlds leave this unset.
    /// </summary>
    public (int width, int height)? outputSize { get; init; }

    /// <summary>
    /// Restores an independent full scene set without retaining a checkpoint.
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
    public Task RestoreAsync(
        ScriptExecutionChannel channel,
        CancellationToken cancellationToken
    ) => RestoreAsync(channel, null, cancellationToken);

    /// <summary>
    /// Sends the scene set and requires a candidate restoration acknowledgement.
    /// </summary>
    /// <param name="channel">
    /// The authenticated candidate connection.
    /// </param>
    /// <param name="journal">
    /// Optional ordered sender state. Keep the scene bytes immutable while retained by this journal.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels candidate preparation.
    /// </param>
    /// <returns>
    /// Completion after the candidate has restored the scene set.
    /// </returns>
    public async Task RestoreAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        Guid revision = await WriteAsync(channel, journal, cancellationToken).ConfigureAwait(false);
        if (await channel.ReadAsync(1, cancellationToken).ConfigureAwait(false) is not [SCENES_RESTORED])
        {
            throw new InvalidDataException("The script execution worker did not restore the scene set.");
        }
        journal?.Commit(revision, scenes);
    }

    /// <summary>
    /// Reads a single optional scene set and validates its size before allocating the payloads.
    /// </summary>
    /// <param name="channel">
    /// The authenticated connection transferring the scene payload.
    /// </param>
    /// <param name="journal">
    /// Matching receiver state for ordered checkpoint transfers, or null for standalone payloads.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels reception.
    /// </param>
    /// <returns>
    /// The ordered scene set, or null when the peer closed before transferring a set.
    /// </returns>
    public static async ValueTask<ScriptExecutionSceneSet?> ReceiveAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        byte[]? header = await channel.ReadAsync(
            HEADER_SIZE + SCENE_LIMIT * (sizeof(int) + 1) + SIMULATION_STATE_LIMIT
            + ScriptExecutionSceneJournal.MaskSize(SCENE_BYTES_LIMIT) + ANIMATION_BYTES_LIMIT + ScriptExecutionFrame.INPUT_BYTES_LIMIT,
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
        int animationLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(ANIMATION_OFFSET));
        int inputLength = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(INPUT_OFFSET));
        byte flags = header[SEED_FLAG_OFFSET];
        bool audioOnly = (flags & 2) != 0;
        int hasSeed = flags & 1;
        int seed = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(SEED_OFFSET));
        int width = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(WIDTH_OFFSET));
        int height = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(HEIGHT_OFFSET));
        var active = new Guid(header.AsSpan(1, ID_SIZE));
        var basis = new Guid(header.AsSpan(BASE_OFFSET, ID_SIZE));
        var revision = new Guid(header.AsSpan(REVISION_OFFSET, ID_SIZE));
        if (count is < 0 or > SCENE_LIMIT || stateLength is < 0 or > SIMULATION_STATE_LIMIT
            || animationLength is < 0 or > ANIMATION_BYTES_LIMIT || inputLength is < 0 or > ScriptExecutionFrame.INPUT_BYTES_LIMIT
            || stateLength == 0 && (animationLength != 0 || inputLength != 0)
            || header.Length < HEADER_SIZE + count * sizeof(int) + stateLength
            || basis != (journal?.revision ?? Guid.Empty)
            || basis != Guid.Empty && (revision == Guid.Empty || revision == basis)
            || revision != Guid.Empty && journal is null
            || count == 0 && active != Guid.Empty
            || flags > 2 || hasSeed == 0 && seed != 0 || hasSeed == 1 && stateLength != 0
            || audioOnly && (count != 0 || stateLength != 0 || width != 0 || height != 0 || revision != Guid.Empty)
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

        int maskOffset = HEADER_SIZE + count * sizeof(int);
        int dataEnd = maskOffset;
        if (basis != Guid.Empty)
        {
            foreach (int length in lengths)
            {
                dataEnd += ScriptExecutionSceneJournal.MaskSize(length);
            }
        }
        if (header.Length != dataEnd + stateLength + animationLength + inputLength)
        {
            throw new InvalidDataException("The checkpoint block map has an invalid length.");
        }
        var scenes = new ReadOnlyMemory<byte>[count];
        for (int index = 0; index < count; index++)
        {
            int length = lengths[index];
            if (basis == Guid.Empty)
            {
                byte[] complete = GC.AllocateUninitializedArray<byte>(length);
                await ReadPayloadAsync(channel, complete, cancellationToken).ConfigureAwait(false);
                scenes[index] = complete;
                continue;
            }
            ReadOnlyMemory<byte> mask = header.AsMemory(maskOffset, ScriptExecutionSceneJournal.MaskSize(length));
            maskOffset += mask.Length;
            ReadOnlyMemory<byte> previous = journal!.ValidateMask(index, length, mask.Span);
            if (length == previous.Length && !mask.Span.ContainsAnyExcept((byte)0))
            {
                scenes[index] = previous;
                continue;
            }
            byte[] scene = GC.AllocateUninitializedArray<byte>(length);
            previous[..Math.Min(previous.Length, length)].CopyTo(scene);
            foreach ((int offset, int size) in ScriptExecutionSceneJournal.ChangedRanges(mask, length))
            {
                await ReadPayloadAsync(channel, scene.AsMemory(offset, size), cancellationToken).ConfigureAwait(false);
            }
            scenes[index] = scene;
        }
        if (revision != Guid.Empty)
        {
            journal!.Commit(revision, scenes);
        }
        return new ScriptExecutionSceneSet(active == Guid.Empty ? null : active, scenes)
        {
            randomSeed = hasSeed == 1 ? seed : null,
            audioOnly = audioOnly,
            outputSize = width == 0 ? null : (width, height),
            simulationState = header.AsMemory(dataEnd, stateLength),
            animationState = header.AsMemory(dataEnd + stateLength, animationLength),
            inputState = header.AsMemory(dataEnd + stateLength + animationLength, inputLength)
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

    internal async ValueTask<Guid> WriteAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneJournal? journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(scenes);
        if (scenes.Count > SCENE_LIMIT || simulationState.Length > SIMULATION_STATE_LIMIT
            || animationState.Length > ANIMATION_BYTES_LIMIT || inputState.Length > ScriptExecutionFrame.INPUT_BYTES_LIMIT
            || simulationState.IsEmpty && (!animationState.IsEmpty || !inputState.IsEmpty)
            || activeSceneID == Guid.Empty || scenes.Count == 0 && activeSceneID is not null
            || randomSeed.HasValue && !simulationState.IsEmpty
            || audioOnly && (scenes.Count != 0 || randomSeed.HasValue || !simulationState.IsEmpty
                             || outputSize.HasValue || journal is not null)
            || outputSize is { } output && ScriptExecutionRenderedFrame.GetPixelSize(output.width, output.height) == 0
        ) {
            throw new InvalidDataException("The script execution scene set has an invalid header.");
        }

        Guid basis = journal?.revision ?? Guid.Empty;
        Guid revision = journal is null ? Guid.Empty : Guid.NewGuid();
        int maskOffset = HEADER_SIZE + scenes.Count * sizeof(int);
        int headerLength = maskOffset + simulationState.Length + animationState.Length + inputState.Length;
        int remaining = SCENE_BYTES_LIMIT;
        foreach (ReadOnlyMemory<byte> scene in scenes)
        {
            remaining -= RequirePayloadLength(scene.Length, remaining);
            if (basis != Guid.Empty)
            {
                headerLength += ScriptExecutionSceneJournal.MaskSize(scene.Length);
            }
        }
        var header = new byte[headerLength];
        basis.TryWriteBytes(header.AsSpan(BASE_OFFSET));
        revision.TryWriteBytes(header.AsSpan(REVISION_OFFSET));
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
        if (audioOnly)
        {
            header[SEED_FLAG_OFFSET] = 2;
        }
        int cursor = maskOffset;
        for (int index = 0; index < scenes.Count; index++)
        {
            ReadOnlyMemory<byte> scene = scenes[index];
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(HEADER_SIZE + index * sizeof(int)), scene.Length);
            if (basis != Guid.Empty)
            {
                int size = ScriptExecutionSceneJournal.MaskSize(scene.Length);
                journal!.MarkChanges(index, scene.Span, header.AsSpan(cursor, size));
                cursor += size;
            }
        }
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(ANIMATION_OFFSET), animationState.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(INPUT_OFFSET), inputState.Length);
        simulationState.CopyTo(header.AsMemory(cursor));
        animationState.CopyTo(header.AsMemory(cursor + simulationState.Length));
        inputState.CopyTo(header.AsMemory(cursor + simulationState.Length + animationState.Length));

        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        foreach (ReadOnlyMemory<byte> scene in scenes)
        {
            if (basis == Guid.Empty)
            {
                await WritePayloadAsync(channel, scene, cancellationToken).ConfigureAwait(false);
                continue;
            }
            ReadOnlyMemory<byte> mask = header.AsMemory(maskOffset, ScriptExecutionSceneJournal.MaskSize(scene.Length));
            maskOffset += mask.Length;
            foreach ((int offset, int size) in ScriptExecutionSceneJournal.ChangedRanges(mask, scene.Length))
            {
                await WritePayloadAsync(channel, scene.Slice(offset, size), cancellationToken).ConfigureAwait(false);
            }
        }
        return revision;
    }

    private static async ValueTask WritePayloadAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> pending,
        CancellationToken cancellationToken
    ) {
        while (!pending.IsEmpty)
        {
            int length = Math.Min(pending.Length, CHUNK_SIZE);
            await channel.WriteAsync(pending[..length], cancellationToken).ConfigureAwait(false);
            pending = pending[length..];
        }
    }

    private static async ValueTask ReadPayloadAsync(
        ScriptExecutionChannel channel,
        Memory<byte> pending,
        CancellationToken cancellationToken
    ) {
        while (!pending.IsEmpty)
        {
            int length = Math.Min(pending.Length, CHUNK_SIZE);
            await channel.ReadFrameIntoAsync(pending[..length], cancellationToken).ConfigureAwait(false);
            pending = pending[length..];
        }
    }

    private static int RequirePayloadLength(
        int length,
        int remaining
    ) => length > 0 && length <= remaining
         ? length
         : throw new InvalidDataException("The script execution scene set exceeds its payload budget.");
}
