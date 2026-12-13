using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;

namespace Inno.Editor.Features.Tests;

[AssetImporter("tests.editor.audio-preview")]
internal sealed class EditorAudioPreviewImporter : AssetImporter<AudioClipAsset>
{
    /// <summary>
    /// Creates the preview lease test's importer.
    /// </summary>
    public EditorAudioPreviewImporter() {}

    /// <inheritdoc/>
    public override IReadOnlyList<string> supportedExtensions { get; } = [".previewtone"];

    /// <inheritdoc/>
    protected override async ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<AudioClipAsset> output,
        CancellationToken cancellationToken
    ) {
        output.SetAsset(new AudioClipAsset());
        var metadata = new AudioClipMetadata(new AudioCodecID("fixture/previewtone"), 1, 48_000, 128, context.sourceBytes.Length)
        {
            requiresStreamDecoder = true
        };
        await output.WriteArtifactAsync("runtime", new AudioClipMetadataCodec().Encode(metadata), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await output.WriteArtifactAsync("audio-data", context.sourceBytes, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
