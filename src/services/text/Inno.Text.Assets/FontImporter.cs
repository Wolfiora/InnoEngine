using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Serialization;

namespace Inno.Text.Assets;

/// <summary>
/// Imports OpenType fonts into compact metadata and immutable encoded font artifacts.
/// </summary>
[AssetImporter(IMPORTER_ID)]
public sealed class FontImporter : AssetImporter<FontAsset>
{
    /// <summary>
    /// The registered importer identity for OpenType font files.
    /// </summary>
    public const string IMPORTER_ID = "inno.text.font";

    private readonly FontMetadataCodec m_fontMetadataCodec = new();

    /// <summary>
    /// Gets the supported OpenType source extensions.
    /// </summary>
    public override IReadOnlyList<string> supportedExtensions { get; } = [".ttf", ".otf", ".ttc", ".otc"];

    /// <inheritdoc/>
    public override ISerializable CreateImportSettings() => new FontImportSettings();

    /// <summary>
    /// Validates the source container and emits font data and runtime metadata.
    /// </summary>
    /// <param name="context">
    /// The source import context.
    /// </param>
    /// <param name="output">
    /// The candidate artifact writer.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation observed by artifact writes.
    /// </param>
    /// <returns>
    /// An operation that completes after the font artifacts are staged.
    /// </returns>
    protected override async ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<FontAsset> output,
        CancellationToken cancellationToken
    ) {
        FontMetadata metadata = ReadMetadata(context.sourceBytes.Span);
        output.SetAsset(new FontAsset());
        await output.WriteArtifactAsync(
            "runtime",
            m_fontMetadataCodec.Encode(metadata),
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        await output.WriteArtifactAsync("font-data", context.sourceBytes, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static FontMetadata ReadMetadata(ReadOnlySpan<byte> source)
    {
        if (source.Length < 12)
        {
            throw new InvalidDataException("The font source is truncated.");
        }
        uint signature = BinaryPrimitives.ReadUInt32BigEndian(source);
        int faceCount;
        if (signature == 0x7474_6366)
        {
            uint count = BinaryPrimitives.ReadUInt32BigEndian(source[8..]);
            if (count is 0 or > 65_535 || source.Length < checked(12 + ((int)count * 4)))
            {
                throw new InvalidDataException("The OpenType collection header is invalid.");
            }
            faceCount = (int)count;
        }
        else if (signature is 0x0001_0000 or 0x4F54_544F or 0x7472_7565 or 0x7479_7031)
        {
            faceCount = 1;
        }
        else
        {
            throw new InvalidDataException("The source is not a supported sfnt or OpenType collection.");
        }
        return new FontMetadata(faceCount, source.Length);
    }
}
