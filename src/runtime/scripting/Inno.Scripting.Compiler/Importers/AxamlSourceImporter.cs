using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Scripting.Compiler;

[AssetImporter("inno.editor.axaml-source")]
internal sealed class AxamlSourceImporter : AssetImporter<TextAsset>
{
    /// <summary>
    /// Gets the authoring-only scope of the markup source.
    /// </summary>
    public override AssetDeploymentScope deploymentScope => AssetDeploymentScope.AuthoringOnly;

    /// <summary>
    /// Gets the markup source extensions handled by this importer.
    /// </summary>
    public override IReadOnlyList<string> supportedExtensions { get; } = [".axaml"];

    /// <summary>
    /// Records the markup as text and preserves the original source bytes.
    /// </summary>
    /// <param name="context">
    /// The source and services available to the import.
    /// </param>
    /// <param name="output">
    /// The writer for the text asset and original source artifact.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels the import before publication.
    /// </param>
    /// <returns>
    /// The operation that stages the original source.
    /// </returns>
    protected override ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<TextAsset> output,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        output.SetAsset(new TextAsset(context.ReadUtf8Text(), "xml"));
        return output.WriteArtifactAsync("source", context.sourceBytes, cancellationToken: cancellationToken);
    }
}
