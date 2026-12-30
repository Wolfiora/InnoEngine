using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Execution;

public sealed partial class ScriptExecutionFrame
{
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
        byte[] metadata = await channel.ReadAsync(cancellationToken).ConfigureAwait(false)
                          ?? throw new EndOfStreamException("Missing document metadata.");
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
);
