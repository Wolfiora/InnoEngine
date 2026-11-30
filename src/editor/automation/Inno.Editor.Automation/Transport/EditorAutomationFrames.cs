using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

internal static class EditorAutomationFrames
{
    internal static async Task<byte[]?> ReadAsync(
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
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > EditorAutomationProtocol.C_MAX_MESSAGE_BYTES)
        {
            throw new InvalidDataException("The automation frame exceeds protocol bounds.");
        }
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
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
}
