using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

public sealed partial class ScriptExecutionFrame
{
    private const byte SCENE_EDIT = 29;
    private const byte READ_HIERARCHY = 30;
    private const byte READ_SCENE_INSPECTION = 31;
    private const byte HIERARCHY_DELTA = 1;
    private const byte HIERARCHY_SEGMENTS = 3;
    private const int HIERARCHY_REQUEST_SIZE = 1 + sizeof(long);
    private const int INSPECTION_REQUEST_SIZE = 1 + 16 + sizeof(int);
    private const int SCENE_EDIT_HEADER_SIZE = 1 + ScriptExecutionControl.STAMP_SIZE;
    private const int SCENE_EDIT_RECEIPT_SIZE = sizeof(long) + 1;

    /// <summary>
    /// Maximum detached scene payload transported in one scene edit exchange.
    /// </summary>
    public const int SCENE_EDIT_BYTES_LIMIT = 64 * 1024 - SCENE_EDIT_HEADER_SIZE;

    /// <summary>
    /// Exchanges one generation-bound scene request on the existing execution connection.
    /// </summary>
    /// <param name="channel">
    /// The published generation's authenticated connection.
    /// </param>
    /// <param name="payload">
    /// The bounded request encoded by the scene owner.
    /// </param>
    /// <param name="control">
    /// The ordered operation state of the connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange; an interrupted exchange does not establish whether the edit ran.
    /// </param>
    /// <returns>
    /// The detached receipt and whether execution of this exchange changed the world.
    /// </returns>
    public async ValueTask<(ReadOnlyMemory<byte> receipt, bool changed)> ExchangeSceneEditAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> payload,
        ScriptExecutionControl control,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(control);
        ArgumentOutOfRangeException.ThrowIfLessThan(payload.Length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(payload.Length, SCENE_EDIT_BYTES_LIMIT);
        var request = new byte[SCENE_EDIT_HEADER_SIZE + payload.Length];
        request[0] = SCENE_EDIT;
        control.Issue(request.AsSpan(1));
        payload.CopyTo(request.AsMemory(SCENE_EDIT_HEADER_SIZE));
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);

        byte[]? response = await channel.ReadAsync(SCENE_EDIT_RECEIPT_SIZE + SCENE_EDIT_BYTES_LIMIT, cancellationToken)
            .ConfigureAwait(false);
        if (response is null || response.Length <= SCENE_EDIT_RECEIPT_SIZE || response[sizeof(long)] > 1
            || BinaryPrimitives.ReadInt64LittleEndian(response) != control.sequence
        ) {
            throw new InvalidDataException("The scene edit acknowledgement is missing or out of order.");
        }
        return (response.AsMemory(SCENE_EDIT_RECEIPT_SIZE), response[sizeof(long)] != 0);
    }

    /// <summary>
    /// Acknowledges a scene edit after the addressed world has completed it.
    /// </summary>
    /// <param name="channel">
    /// The authenticated worker connection.
    /// </param>
    /// <param name="payload">
    /// The bounded receipt encoded by the scene owner.
    /// </param>
    /// <param name="changed">
    /// Whether this exchange changed the world, excluding readback and replayed receipts.
    /// </param>
    /// <param name="control">
    /// The ordered operation state of the connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels delivery without rolling back an applied edit.
    /// </param>
    /// <returns>
    /// Completion after the acknowledgement has been sent.
    /// </returns>
    public ValueTask ReplyToSceneEditAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> payload,
        bool changed,
        ScriptExecutionControl control,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(control);
        ArgumentOutOfRangeException.ThrowIfLessThan(payload.Length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(payload.Length, SCENE_EDIT_BYTES_LIMIT);
        var response = new byte[SCENE_EDIT_RECEIPT_SIZE + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(response, control.sequence);
        response[sizeof(long)] = changed ? (byte)1 : (byte)0;
        payload.CopyTo(response.AsMemory(SCENE_EDIT_RECEIPT_SIZE));
        return channel.WriteAsync(response, cancellationToken);
    }

    /// <summary>
    /// Reads the current worker's hierarchy, reconstructing changes against the supplied projection.
    /// </summary>
    /// <param name="channel">
    /// The published worker connection.
    /// </param>
    /// <param name="identity">
    /// The exact worker generation expected in the reply.
    /// </param>
    /// <param name="baseline">
    /// The last accepted baseline for this generation, or null to request a complete hierarchy.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// The current immutable hierarchy, or null when the owner cannot publish one within its budget.
    /// </returns>
    public async ValueTask<ScriptExecutionHierarchy?> ReadHierarchyAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        ScriptExecutionHierarchy? baseline,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (baseline is not null && (baseline.identity != identity || baseline.sequence <= 0))
        {
            throw new ArgumentException("The hierarchy baseline belongs to a different projection.", nameof(baseline));
        }
        long acceptedSequence = baseline?.sequence ?? 0;
        while (true)
        {
            var request = new byte[HIERARCHY_REQUEST_SIZE];
            request[0] = READ_HIERARCHY;
            BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(1), baseline?.sequence ?? 0);
            await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            byte[] response = await channel.ReadAsync(cancellationToken).ConfigureAwait(false)
                              ?? throw new EndOfStreamException("The execution worker closed before publishing the hierarchy.");
            channel.snapshotRejection = ReadRejection(response);
            if (channel.snapshotRejection is not null) return null;
            if (response is [HIERARCHY_SEGMENTS, ..])
            {
                if (response.Length != 1 + sizeof(int))
                {
                    throw new InvalidDataException("The hierarchy segment header is malformed.");
                }
                int length = BinaryPrimitives.ReadInt32LittleEndian(response.AsSpan(1));
                if (length is <= ScriptExecutionChannel.FRAME_LIMIT or > ScriptExecutionHierarchy.BYTE_LIMIT)
                {
                    throw new InvalidDataException($"The hierarchy length {length} is outside the segmented transfer budget.");
                }
                response = GC.AllocateUninitializedArray<byte>(length);
                await channel.ReadPayloadAsync(response, cancellationToken).ConfigureAwait(false);
            }
            if (response is not [HIERARCHY_DELTA, ..])
            {
                SceneEditJsonContext.Default.BindEditContracts();
                ScriptExecutionHierarchy snapshot = ScriptExecutionHierarchy.Decode(response, identity);
                return snapshot.sequence > acceptedSequence
                       ? snapshot
                       : throw new InvalidDataException("The worker returned an out-of-order hierarchy snapshot.");
            }
            if (baseline is null)
            {
                throw new InvalidDataException("The worker returned a hierarchy change without a baseline.");
            }
            if (ScriptExecutionHierarchyDelta.Apply(response.AsSpan(1), identity, baseline) is { } updated)
            {
                return updated;
            }
            baseline = null;
        }
    }

    /// <summary>
    /// Decodes the last accepted hierarchy publication sequence.
    /// </summary>
    /// <param name="request">
    /// The hierarchy request body, excluding the command byte.
    /// </param>
    /// <returns>
    /// The non-negative sequence. Zero requests a complete hierarchy.
    /// </returns>
    public long DecodeHierarchySequence(ReadOnlySpan<byte> request)
    {
        if (request.Length != sizeof(long) || BinaryPrimitives.ReadInt64LittleEndian(request) is < 0)
        {
            throw new InvalidDataException("The hierarchy request has an invalid baseline sequence.");
        }
        return BinaryPrimitives.ReadInt64LittleEndian(request);
    }

    /// <summary>
    /// Publishes changes for a matching baseline, a complete snapshot to resynchronize, or unavailability.
    /// </summary>
    /// <param name="channel">
    /// The worker connection.
    /// </param>
    /// <param name="hierarchy">
    /// The detached hierarchy, or null when unavailable.
    /// </param>
    /// <param name="previous">
    /// The previously sent hierarchy on this connection.
    /// </param>
    /// <param name="baseSequence">
    /// The acknowledged hierarchy publication sequence from the request.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels delivery.
    /// </param>
    /// <returns>
    /// Completion after delivery.
    /// </returns>
    public async ValueTask ReplyHierarchyAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionHierarchy? hierarchy,
        ScriptExecutionHierarchy? previous,
        long baseSequence,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (hierarchy is null)
        {
            await RejectSnapshotAsync(channel, "The hierarchy is unavailable.", cancellationToken).ConfigureAwait(false);
            return;
        }

        using var payload = new HierarchyPayload();
        if (previous is not null && previous.identity == hierarchy.identity
            && previous.sequence == baseSequence && hierarchy.sequence - baseSequence == 1
        ) {
            payload.WriteByte(HIERARCHY_DELTA);
            JsonSerializer.Serialize(
                payload,
                ScriptExecutionHierarchyDelta.Create(previous, hierarchy),
                SceneEditJsonContext.Default.ScriptExecutionHierarchyDelta
            );
        }
        if (payload.Length == 0 || payload.exceeded)
        {
            payload.Reset();
            SceneEditJsonContext.Default.BindEditContracts();
            JsonSerializer.Serialize(payload, hierarchy, SceneEditJsonContext.Default.ScriptExecutionHierarchy);
        }
        if (payload.exceeded)
        {
            await RejectSnapshotAsync(
                channel,
                $"The hierarchy exceeds the {ScriptExecutionHierarchy.BYTE_LIMIT} byte transfer limit.",
                cancellationToken
            ).ConfigureAwait(false);
            return;
        }

        int length = (int)payload.Length;
        ReadOnlyMemory<byte> bytes = payload.GetBuffer().AsMemory(0, length);
        if (length <= ScriptExecutionChannel.FRAME_LIMIT)
        {
            await channel.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        var header = new byte[1 + sizeof(int)];
        header[0] = HIERARCHY_SEGMENTS;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), length);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await channel.WritePayloadAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a bounded inspection from the existing worker connection.
    /// </summary>
    /// <param name="channel">
    /// The published worker connection.
    /// </param>
    /// <param name="identity">
    /// The exact published generation.
    /// </param>
    /// <param name="target">
    /// The exact scene object to inspect.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// The detached inspection, or null when unavailable.
    /// </returns>
    public async ValueTask<ScriptExecutionInspection?> ReadSceneInspectionAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget target,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        var request = new byte[INSPECTION_REQUEST_SIZE];
        request[0] = READ_SCENE_INSPECTION;
        target.persistentID.TryWriteBytes(request.AsSpan(1, 16));
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(17), target.runtimeID);
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        byte[] response = await channel.ReadAsync(ScriptExecutionInspection.BYTE_LIMIT, cancellationToken).ConfigureAwait(false)
                          ?? throw new EndOfStreamException("The worker closed before publishing the inspection.");
        return response is [0] ? null : ScriptExecutionInspection.Decode(response, identity, target);
    }

    /// <summary>
    /// Reads the exact target encoded in a classified inspection request.
    /// </summary>
    /// <param name="request">
    /// The inspection request body, excluding the command byte.
    /// </param>
    /// <returns>
    /// The requested scene address.
    /// </returns>
    public ScriptExecutionSceneTarget DecodeSceneInspectionTarget(ReadOnlySpan<byte> request)
    {
        if (request.Length != INSPECTION_REQUEST_SIZE - 1)
        {
            throw new InvalidDataException("The inspection request has an invalid target.");
        }
        return new(new Guid(request[..16]), BinaryPrimitives.ReadInt32LittleEndian(request[16..]));
    }

    /// <summary>
    /// Replies with detached inspection data, or reports that it is unavailable.
    /// </summary>
    /// <param name="channel">
    /// The authenticated worker connection.
    /// </param>
    /// <param name="inspection">
    /// The captured properties, if available.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels delivery.
    /// </param>
    /// <returns>
    /// Completion after the reply.
    /// </returns>
    public ValueTask ReplySceneInspectionAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionInspection? inspection,
        CancellationToken cancellationToken
    ) => ReplySceneInspectionAsync(
        channel,
        inspection,
        static (
            send,
            _
        ) => send(),
        cancellationToken
    );

    /// <summary>
    /// Schedules detached inspection encoding and delivery in the connection's write order.
    /// </summary>
    /// <param name="channel">
    /// The authenticated worker connection.
    /// </param>
    /// <param name="inspection">
    /// The captured properties, if available.
    /// </param>
    /// <param name="schedule">
    /// The worker-owned scheduler. The returned task must represent the whole callback.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels delivery.
    /// </param>
    /// <returns>
    /// Completion after the reply.
    /// </returns>
    public ValueTask ReplySceneInspectionAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionInspection? inspection,
        Func<Func<Task>, CancellationToken, Task> schedule,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(schedule);
        return channel.WriteDetachedAsync(Encode, schedule, cancellationToken);

        ReadOnlyMemory<byte> Encode()
        {
            byte[]? bytes = inspection?.Encode();
            return bytes is not null && bytes.Length <= ScriptExecutionInspection.BYTE_LIMIT ? bytes : new byte[] { 0 };
        }
    }

    // Keep the entire reply private until it fits. A rejected delta can still be replaced by a smaller baseline.
    private sealed class HierarchyPayload : MemoryStream
    {
        /// <inheritdoc/>
        public override void Write(
            byte[] buffer,
            int offset,
            int count
        ) {
            if (exceeded || Length + count > ScriptExecutionHierarchy.BYTE_LIMIT)
            {
                exceeded = true;
                return;
            }
            base.Write(buffer, offset, count);
        }

        internal bool exceeded { get; private set; }

        internal void Reset()
        {
            SetLength(0);
            exceeded = false;
        }
    }
}
