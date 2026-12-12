using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

/// <summary>
/// Authenticates the first exchange on a private execution connection against a launch secret
/// and verifies that both peers use the same product and contract build.
/// </summary>
public static class ScriptExecutionHandshake
{
    private const int PRODUCT_OFFSET = 1;
    private const int CONTRACT_OFFSET = PRODUCT_OFFSET + 16;
    private const int SESSION_OFFSET = CONTRACT_OFFSET + 16;
    private const int GENERATION_OFFSET = SESSION_OFFSET + 16;
    private const int BODY_LENGTH = GENERATION_OFFSET + sizeof(long);
    private const int FRAME_LENGTH = BODY_LENGTH + HMACSHA256.HashSizeInBytes;
    private const byte HOST_PROOF = 1;
    private const byte WORKER_PROOF = 2;

    private static readonly Guid CONTRACT_ID = typeof(ScriptExecutionHandshake).Module.ModuleVersionId;

    /// <summary>
    /// Authenticates the launched worker and binds the connection to the specified execution generation.
    /// </summary>
    /// <param name="channel">
    /// The private connection before any execution messages have been exchanged.
    /// </param>
    /// <param name="identity">
    /// The nonempty product and project session identity and positive generation.
    /// </param>
    /// <param name="secret">
    /// A fresh 32-byte cryptographic secret shared only with this launched worker.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the handshake before the connection enters service.
    /// </param>
    /// <returns>
    /// A task that completes after the expected worker proof has been verified.
    /// </returns>
    public static async ValueTask InitiateAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ValidateSecret(secret);
        if (identity.productBuildID == Guid.Empty || identity.sessionID == Guid.Empty || identity.generation <= 0)
        {
            throw new ArgumentException("An execution handshake needs a complete generation identity.", nameof(identity));
        }
        var frame = new byte[FRAME_LENGTH];
        _ = identity.productBuildID.TryWriteBytes(frame.AsSpan(PRODUCT_OFFSET, 16));
        _ = CONTRACT_ID.TryWriteBytes(frame.AsSpan(CONTRACT_OFFSET, 16));
        _ = identity.sessionID.TryWriteBytes(frame.AsSpan(SESSION_OFFSET, 16));
        BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(GENERATION_OFFSET), identity.generation);
        Sign(frame, HOST_PROOF, secret.Span);
        await channel.WriteAsync(frame, cancellationToken).ConfigureAwait(false);

        byte[] response = await ReadProofAsync(channel, WORKER_PROOF, secret, cancellationToken).ConfigureAwait(false);
        if (!response.AsSpan(PRODUCT_OFFSET, BODY_LENGTH - PRODUCT_OFFSET)
            .SequenceEqual(frame.AsSpan(PRODUCT_OFFSET, BODY_LENGTH - PRODUCT_OFFSET))
        ) {
            throw new InvalidDataException("The script execution worker acknowledged a different generation.");
        }
    }

    /// <summary>
    /// Authenticates the Editor before accepting its project session or generation.
    /// </summary>
    /// <param name="channel">
    /// The private connection inherited from the Editor that launched this worker.
    /// </param>
    /// <param name="productBuildID">
    /// The build identity read from this worker's shipped Editor entry.
    /// </param>
    /// <param name="secret">
    /// The launch secret provided to this worker outside the framed connection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the handshake before the worker accepts any execution messages.
    /// </param>
    /// <returns>
    /// The authenticated execution generation.
    /// </returns>
    public static async ValueTask<ScriptExecutionIdentity> AcceptAsync(
        ScriptExecutionChannel channel,
        Guid productBuildID,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ValidateSecret(secret);
        byte[] frame = await ReadProofAsync(channel, HOST_PROOF, secret, cancellationToken).ConfigureAwait(false);
        var identity = new ScriptExecutionIdentity(
            new Guid(frame.AsSpan(PRODUCT_OFFSET, 16)),
            new Guid(frame.AsSpan(SESSION_OFFSET, 16)),
            BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(GENERATION_OFFSET))
        );
        if (identity.productBuildID == Guid.Empty || identity.productBuildID != productBuildID
            || new Guid(frame.AsSpan(CONTRACT_OFFSET, 16)) != CONTRACT_ID
            || identity.sessionID == Guid.Empty || identity.generation <= 0
        ) {
            throw new InvalidDataException("The script execution handshake does not match the installed product and contract.");
        }
        Sign(frame, WORKER_PROOF, secret.Span);
        await channel.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        return identity;
    }

    private static async ValueTask<byte[]> ReadProofAsync(
        ScriptExecutionChannel channel,
        byte role,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    ) {
        byte[]? frame = await channel.ReadAsync(FRAME_LENGTH, cancellationToken).ConfigureAwait(false);
        if (frame is not { Length: FRAME_LENGTH } || frame[0] != role)
        {
            throw new InvalidDataException("The script execution handshake frame is missing or malformed.");
        }
        Span<byte> proof = stackalloc byte[HMACSHA256.HashSizeInBytes];
        _ = HMACSHA256.HashData(secret.Span, frame.AsSpan(0, BODY_LENGTH), proof);
        if (!CryptographicOperations.FixedTimeEquals(proof, frame.AsSpan(BODY_LENGTH)))
        {
            throw new InvalidDataException("The script execution handshake could not authenticate the peer.");
        }
        return frame;
    }

    private static void Sign(
        Span<byte> frame,
        byte role,
        ReadOnlySpan<byte> secret
    ) {
        frame[0] = role;
        _ = HMACSHA256.HashData(secret, frame[..BODY_LENGTH], frame[BODY_LENGTH..]);
    }

    private static void ValidateSecret(ReadOnlyMemory<byte> secret)
    {
        if (secret.Length != HMACSHA256.HashSizeInBytes)
        {
            throw new ArgumentException("The execution launch secret must contain 32 bytes.", nameof(secret));
        }
    }
}
