using System;
using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Binds a private inherited pipe to one build, canonical project, role and session.
/// Messages are ordered and authenticated before dispatch, including their direction and deadline.
/// </summary>
internal sealed class ScriptRoleConnection : IDisposable
{
    internal const string SECRET_NAME = "INNO_SCRIPT_LAUNCH";
    internal const int LIMIT = ScriptExecutionChannel.MESSAGE_LIMIT;
    internal const int TIMEOUT_SECONDS = 180;
    private const int CHUNK = 1024 * 1024;
    private const int HEADER_SIZE = 29;

    private readonly ScriptExecutionChannel m_channel;
    private readonly Guid m_build;
    private readonly byte[] m_secret;
    private readonly ScriptWorkerRole m_role;
    private Guid m_session;
    private long m_sequence;

    internal ScriptRoleConnection(
        Stream input,
        Stream output,
        ScriptWorkerRole role,
        string directory,
        byte[] secret,
        string? entryAssembly = null
    ) {
        m_channel = new ScriptExecutionChannel(input, output);
        m_role = role;
        m_secret = secret;
        Guid product = Assembly.GetEntryAssembly()!.ManifestModule.ModuleVersionId;
        if (entryAssembly is not null)
        {
            using FileStream stream = File.OpenRead(entryAssembly);
            using var image = new PEReader(stream);
            MetadataReader metadata = image.GetMetadataReader();
            product = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        }
        Guid contract = typeof(ScriptRoleConnection).Module.ModuleVersionId;
        string project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        byte[] context = Encoding.UTF8.GetBytes($"{product:N}/{contract:N}/{role}/{project}");
        m_build = new Guid(SHA256.HashData(context).AsSpan(0, 16));
    }

    /// <summary>
    /// Clears authentication material when this role connection retires.
    /// </summary>
    public void Dispose() => CryptographicOperations.ZeroMemory(m_secret);

    internal async Task ConnectAsync(
        Guid session,
        CancellationToken cancellationToken
    ) {
        var identity = new ScriptExecutionIdentity(m_build, session, (long)m_role);
        await new ScriptExecutionHandshake().InitiateAsync(m_channel, identity, m_secret, cancellationToken).ConfigureAwait(false);
        m_session = session;
    }

    internal async Task AcceptAsync(CancellationToken cancellationToken)
    {
        ScriptExecutionIdentity identity = await new ScriptExecutionHandshake().AcceptAsync(
            m_channel,
            m_build,
            m_secret,
            cancellationToken
        ).ConfigureAwait(false);
        if (identity.generation != (long)m_role)
        {
            throw new InvalidDataException("The connection was authenticated for a different scripting role.");
        }
        m_session = identity.sessionID;
    }

    internal async Task SendAsync(
        Ticket ticket,
        byte[] payload,
        bool response,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length > LIMIT)
        {
            throw new InvalidDataException($"The role payload exceeds {LIMIT} bytes.");
        }
        var header = new byte[HEADER_SIZE + HMACSHA256.HashSizeInBytes];
        header[0] = response ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), checked(++m_sequence));
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(9), ticket.revision);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(17), ticket.deadline);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(25), payload.Length);
        Sign(header, payload).CopyTo(header, HEADER_SIZE);
        await m_channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        for (int offset = 0; offset < payload.Length; offset += CHUNK)
        {
            Memory<byte> segment = payload.AsMemory(offset, Math.Min(CHUNK, payload.Length - offset));
            await m_channel.WriteAsync(segment, cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task<Message?> ReceiveAsync(
        bool response,
        CancellationToken cancellationToken
    ) {
        byte[]? header = await m_channel.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (header is null)
        {
            return null;
        }
        if (header.Length != HEADER_SIZE + HMACSHA256.HashSizeInBytes
            || header[0] != (response ? 1 : 0)
            || BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(1)) != checked(++m_sequence)
        ) {
            throw new InvalidDataException("A private scripting frame arrived out of order.");
        }

        long revision = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(9));
        long deadline = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(17));
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(25));
        long now = DateTime.UtcNow.Ticks;
        if (revision <= 0 || deadline <= now || deadline - now > TimeSpan.FromSeconds(TIMEOUT_SECONDS).Ticks
            || length is < 0 or > LIMIT
        ) {
            throw new InvalidDataException("The scripting request has an invalid revision, deadline or size.");
        }

        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromTicks(deadline - now));
        var payload = new byte[length];
        for (int offset = 0; offset < length; offset += CHUNK)
        {
            byte[]? segment = await m_channel.ReadAsync(budget.Token).ConfigureAwait(false);
            if (segment is null || segment.Length != Math.Min(CHUNK, length - offset))
            {
                throw new InvalidDataException("A scripting message segment is missing or has an invalid size.");
            }
            segment.CopyTo(payload, offset);
        }
        if (!CryptographicOperations.FixedTimeEquals(header.AsSpan(HEADER_SIZE), Sign(header, payload))
            || DateTime.UtcNow.Ticks >= deadline
        ) {
            throw new InvalidDataException("A scripting message failed authentication or expired.");
        }
        return new Message(new Ticket(revision, deadline), payload);
    }

    private byte[] Sign(
        byte[] header,
        byte[] payload
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, m_secret);
        hash.AppendData(m_build.ToByteArray());
        hash.AppendData(m_session.ToByteArray());
        hash.AppendData(header, 0, HEADER_SIZE);
        hash.AppendData(payload);
        return hash.GetHashAndReset();
    }

    internal readonly record struct Ticket(
        long revision,
        long deadline
    );

    internal sealed record Message(
        Ticket ticket,
        byte[] payload
    );
}
