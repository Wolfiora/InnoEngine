using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal static class EditorAutomationFrames
{
    internal static async Task<byte[]?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken
    ) {
        int? length = await ReadLengthAsync(stream, cancellationToken).ConfigureAwait(false);
        if (length is null)
        {
            return null;
        }
        if (length is <= 0 or > EditorAutomationProtocol.C_MAX_MESSAGE_BYTES)
        {
            throw new InvalidDataException("The automation frame exceeds protocol bounds.");
        }
        var bytes = new byte[length.Value];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    internal static async Task<string> ReadArtifactAsync(
        Stream stream,
        int byteCount,
        CancellationToken cancellationToken
    ) {
        if (byteCount is < 0 or > EditorAutomationProtocol.C_MAX_ARTIFACT_BYTES)
        {
            throw new InvalidDataException("The automation artifact exceeds protocol bounds.");
        }
        var artifact = new byte[byteCount];
        int offset = 0;
        while (offset < byteCount)
        {
            int count = Math.Min(EditorAutomationProtocol.C_ARTIFACT_CHUNK_BYTES, byteCount - offset);
            if (await ReadLengthAsync(stream, cancellationToken).ConfigureAwait(false) != count)
            {
                throw new InvalidDataException("The automation artifact has a missing or invalid continuation length.");
            }
            await stream.ReadExactlyAsync(artifact.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            offset += count;
        }
        return Convert.ToBase64String(artifact);
    }

    internal static async Task WriteAsync(
        Stream stream,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken
    ) {
        if (bytes.Length <= 0 || bytes.Length > EditorAutomationProtocol.C_MAX_MESSAGE_BYTES)
        {
            throw new InvalidDataException("The automation frame exceeds protocol bounds.");
        }
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task WriteArtifactAsync(
        Stream stream,
        EditorActionArtifact artifact,
        CancellationToken cancellationToken
    ) {
        var chunk = new byte[Math.Min(EditorAutomationProtocol.C_ARTIFACT_CHUNK_BYTES, artifact.byteCount)];
        int offset = 0;
        while (offset < artifact.byteCount)
        {
            int count = Math.Min(chunk.Length, artifact.byteCount - offset);
            artifact.bytes.Slice(offset, count).CopyTo(chunk);
            await WriteAsync(stream, chunk.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            offset += count;
        }
    }

    private static async Task<int?> ReadLengthAsync(
        Stream stream,
        CancellationToken cancellationToken
    ) {
        var header = new byte[4];
        int first = await stream.ReadAsync(header, cancellationToken).ConfigureAwait(false);
        if (first == 0)
        {
            return null;
        }
        await stream.ReadExactlyAsync(header.AsMemory(first), cancellationToken).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32LittleEndian(header);
    }
}
