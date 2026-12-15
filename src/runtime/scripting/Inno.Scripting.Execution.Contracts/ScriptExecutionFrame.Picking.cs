using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

public sealed partial class ScriptExecutionFrame
{
    private const int HIT_SIZE = 20 + 9 * sizeof(float);
    private const byte PICK_SCENE = 32;
    private const int PICK_SIZE = 2 * sizeof(ulong) + 2 * sizeof(float);

    /// <summary>
    /// Encodes a validated click on a displayed Scene image.
    /// </summary>
    /// <param name="pick">
    /// The image and normalized content point.
    /// </param>
    /// <returns>
    /// A bounded worker request.
    /// </returns>
    public ReadOnlyMemory<byte> CreatePickRequest(ScriptExecutionScenePick pick)
    {
        if (!pick.isValid)
        {
            throw new ArgumentOutOfRangeException(nameof(pick));
        }
        var bytes = new byte[1 + PICK_SIZE];
        bytes[0] = PICK_SCENE;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(1), pick.resourceEpoch);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(9), pick.sequence);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(17), pick.x);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(21), pick.y);
        return bytes;
    }

    /// <summary>
    /// Decodes a classified Scene click.
    /// </summary>
    /// <param name="body">
    /// The payload after the command byte.
    /// </param>
    /// <returns>
    /// The image and bounded point.
    /// </returns>
    public ScriptExecutionScenePick DecodePick(ReadOnlySpan<byte> body)
    {
        if (body.Length != PICK_SIZE)
        {
            throw new InvalidDataException("Invalid Scene pick length.");
        }
        var pick = new ScriptExecutionScenePick(
            BinaryPrimitives.ReadUInt64LittleEndian(body),
            BinaryPrimitives.ReadUInt64LittleEndian(body[8..]),
            BinaryPrimitives.ReadSingleLittleEndian(body[16..]),
            BinaryPrimitives.ReadSingleLittleEndian(body[20..])
        );
        return pick.isValid ? pick : throw new InvalidDataException("Invalid Scene pick.");
    }

    /// <summary>
    /// Exchanges a read-only Scene pick with a worker.
    /// </summary>
    /// <param name="channel">
    /// The generation-bound connection.
    /// </param>
    /// <param name="request">
    /// An encoded pick request.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange.
    /// </param>
    /// <returns>
    /// An exact target, an empty target for a miss, or null for an unavailable frame.
    /// </returns>
    public async ValueTask<ScriptExecutionSceneHit?> PickSceneAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> request,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        byte[]? bytes = await channel.ReadAsync(HIT_SIZE, cancellationToken).ConfigureAwait(false);
        if (bytes is [0])
        {
            return null;
        }
        if (bytes is [1])
        {
            return default(ScriptExecutionSceneHit);
        }
        if (bytes is not { Length: HIT_SIZE })
        {
            throw new InvalidDataException("Invalid Scene pick response.");
        }
        var target = new ScriptExecutionSceneTarget(
            new Guid(bytes.AsSpan(0, 16)),
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16))
        );
        if (target.runtimeID <= 0 || target.persistentID == Guid.Empty)
        {
            throw new InvalidDataException("Invalid Scene target.");
        }
        return new ScriptExecutionSceneHit(target, ReadVector(20), ReadVector(32), ReadVector(44));

        Vector3 ReadVector(int offset)
            => new(
                BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset)),
                BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 4)),
                BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 8))
            );
    }

    /// <summary>
    /// Returns the hit from a retained Scene image.
    /// </summary>
    /// <param name="channel">
    /// The generation-bound connection.
    /// </param>
    /// <param name="target">
    /// An exact target, an empty target for a miss, or null for an unavailable image.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels response delivery.
    /// </param>
    /// <returns>
    /// Completion of the response write.
    /// </returns>
    public ValueTask ReplyPickAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionSceneHit? target,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        if (target is not { } hit || hit == default)
        {
            return channel.WriteAsync(new byte[] { target.HasValue ? (byte)1 : (byte)0 }, cancellationToken);
        }
        var bytes = new byte[HIT_SIZE];
        hit.owner.persistentID.TryWriteBytes(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), hit.owner.runtimeID);
        WriteVector(20, hit.origin);
        WriteVector(32, hit.horizontal);
        WriteVector(44, hit.vertical);
        return channel.WriteAsync(bytes, cancellationToken);

        void WriteVector(
            int offset,
            Vector3 value
        ) {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value.X);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 4), value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + 8), value.Z);
        }
    }
}

/// <summary>
/// Addresses a Scene image on the exact worker connection that published it.
/// </summary>
/// <param name="resourceEpoch">
/// Resource generation of the displayed Scene image.
/// </param>
/// <param name="sequence">
/// Published image number, independent of simulation time.
/// </param>
/// <param name="x">
/// Horizontal fraction from the left edge of the content.
/// </param>
/// <param name="y">
/// Vertical fraction from the top edge of the content.
/// </param>
public readonly record struct ScriptExecutionScenePick(
    ulong resourceEpoch,
    ulong sequence,
    float x,
    float y
) {
    internal bool isValid => resourceEpoch > 0 && sequence > 0 && x is >= 0 and < 1 && y is >= 0 and < 1;
}

/// <summary>
/// Captures one hit and its optional frame-local translation handle.
/// </summary>
/// <param name="owner">
/// The exact GameObject address.
/// </param>
/// <param name="origin">
/// Local position at the time of presentation.
/// </param>
/// <param name="horizontal">
/// Local translation per image width to the right, or zero to disable this axis.
/// </param>
/// <param name="vertical">
/// Local translation per image height downwards, or zero to disable this axis.
/// </param>
public readonly record struct ScriptExecutionSceneHit(
    ScriptExecutionSceneTarget owner,
    Vector3 origin,
    Vector3 horizontal,
    Vector3 vertical
);
