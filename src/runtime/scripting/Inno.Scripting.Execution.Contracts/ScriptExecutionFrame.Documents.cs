using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

public sealed partial class ScriptExecutionFrame
{
    private const int DOCUMENT_INPUT_LIMIT = 64 * 1024 * 1024;
    private const int DOCUMENT_KEY_LIMIT = 16 + 32 * 1024;

    /// <summary>
    /// Sends one frozen authoring snapshot and reads its metadata and optional image as a single exchange.
    /// </summary>
    /// <param name="channel">
    /// Authenticated connection to the active preview worker.
    /// </param>
    /// <param name="identity">
    /// Identity of the currently published generation.
    /// </param>
    /// <param name="document">
    /// Detached view parameters, scene sources and output dimensions.
    /// </param>
    /// <param name="journal">
    /// Ordered document transfers for this worker generation. Keep acknowledged scene buffers immutable.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the entire exchange and invalidates the connection.
    /// </param>
    /// <returns>
    /// Metadata and pixels from the same worker submission.
    /// </returns>
    public async ValueTask<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)> RenderDocumentAsync(
        ScriptExecutionChannel channel,
        ScriptExecutionIdentity identity,
        ScriptExecutionDocument document,
        ScriptExecutionSceneJournal journal,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(journal);
        var header = new byte[1 + 2 * sizeof(int)];
        header[0] = RENDER_DOCUMENT;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), document.width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + sizeof(int)), document.height);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await channel.WriteAsync(document.description, cancellationToken).ConfigureAwait(false);
        await document.scenes.RestoreAsync(channel, journal, cancellationToken).ConfigureAwait(false);
        // The scene acknowledgement opens the input window. A metadata length closes it.
        byte[] metadata;
        while (true)
        {
            byte[] request = await channel.ReadAsync(DOCUMENT_KEY_LIMIT, cancellationToken).ConfigureAwait(false)
                             ?? throw new EndOfStreamException("Missing document response.");
            if (request.Length == sizeof(int))
            {
                int length = BinaryPrimitives.ReadInt32LittleEndian(request);
                if (length is <= 0 or > ScriptExecutionChannel.FRAME_LIMIT)
                {
                    throw new InvalidDataException("Invalid document metadata length.");
                }
                metadata = new byte[length];
                await channel.ReadFrameIntoAsync(metadata, cancellationToken).ConfigureAwait(false);
                break;
            }
            if (request.Length < 16 || document.readInput is null)
            {
                throw new InvalidDataException("Unexpected document input request.");
            }
            var id = new Guid(request.AsSpan(0, 16));
            string path = Encoding.UTF8.GetString(request.AsSpan(16));
            if ((id == Guid.Empty) == (path.Length == 0))
            {
                throw new InvalidDataException("A document input requires exactly one address.");
            }
            ReadOnlyMemory<byte> input = document.readInput(id, path);
            var size = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(size, input.Length);
            await channel.WriteAsync(size, cancellationToken).ConfigureAwait(false);
            if (input.Length <= DOCUMENT_INPUT_LIMIT)
            {
                await channel.WritePayloadAsync(input, cancellationToken).ConfigureAwait(false);
            }
        }
        (
            bool changed,
            ScriptExecutionRenderedFrame? output,
            ScriptExecutionTextInput? textInput
        ) = await ReadOutputAsync(channel, identity, (document.width, document.height), cancellationToken).ConfigureAwait(false);
        if (changed || textInput is not null)
        {
            throw new InvalidDataException("Rendering a document cannot modify simulation state.");
        }
        return (metadata, output);
    }

    /// <summary>
    /// Reads a single frozen input between scene acknowledgement and document completion.
    /// </summary>
    /// <param name="channel">
    /// The current worker connection.
    /// </param>
    /// <param name="id">
    /// Persistent identity, or empty for a path lookup.
    /// </param>
    /// <param name="path">
    /// Canonical source path, or empty for an identity lookup.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the entire exchange.
    /// </param>
    /// <returns>
    /// Detached bytes, or empty when the snapshot contains no matching input.
    /// </returns>
    public async ValueTask<ReadOnlyMemory<byte>> ReadDocumentInputAsync(
        ScriptExecutionChannel channel,
        Guid id,
        string path,
        CancellationToken cancellationToken
    ) {
        int length = Encoding.UTF8.GetByteCount(path);
        if (length > DOCUMENT_KEY_LIMIT - 16 || (id == Guid.Empty) == (length == 0))
        {
            throw new ArgumentException("Invalid document input address.");
        }
        var request = new byte[16 + length];
        id.TryWriteBytes(request);
        Encoding.UTF8.GetBytes(path, request.AsSpan(16));
        await channel.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        var header = new byte[sizeof(int)];
        await channel.ReadFrameIntoAsync(header, cancellationToken).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 0 or > DOCUMENT_INPUT_LIMIT)
        {
            throw new InvalidDataException("The authoring input exceeds the document transfer limit.");
        }
        var bytes = new byte[size];
        await channel.ReadPayloadAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>
    /// Closes document input reads and publishes metadata before the optional frame.
    /// </summary>
    /// <param name="channel">
    /// Current worker connection.
    /// </param>
    /// <param name="metadata">
    /// Encoded view or provider diagnostic.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the entire exchange.
    /// </param>
    /// <returns>
    /// Completion of both writes.
    /// </returns>
    public async ValueTask ReplyDocumentAsync(
        ScriptExecutionChannel channel,
        ReadOnlyMemory<byte> metadata,
        CancellationToken cancellationToken
    ) {
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, metadata.Length);
        await channel.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await channel.WriteAsync(metadata, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Describes one read-only document view in a published preview generation.
/// </summary>
/// <param name="width">
/// Physical image width.
/// </param>
/// <param name="height">
/// Physical image height.
/// </param>
/// <param name="description">
/// A bounded rendering description owned by the requesting editor feature.
/// </param>
/// <param name="scenes">
/// Immutable serialized scenes, empty for an asset-only view.
/// </param>
public sealed record ScriptExecutionDocument(
    int width,
    int height,
    ReadOnlyMemory<byte> description,
    ScriptExecutionSceneSet scenes
)
{
    /// <summary>
    /// Gets the detached, read-only input resolver for this submission. It must be safe off the editor thread.
    /// Leave null for documents without authoring inputs.
    /// </summary>
    public Func<Guid, string, ReadOnlyMemory<byte>>? readInput { get; init; }
}
