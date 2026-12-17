using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Assets.Pipeline.Tests;

[AssetImporter("tests.extension-dependent")]
internal sealed class ExtensionDependentImporter : AssetImporter<ExtensionDependentAsset>
{
    public override IReadOnlyList<string> supportedExtensions { get; } = [".extensionasset"];

    internal Func<bool>? tryResolve { get; set; }

    protected override ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<ExtensionDependentAsset> output,
        CancellationToken cancellationToken
    ) {
        if (tryResolve?.Invoke() != true)
        {
            throw new AssetImportExtensionUnavailableException("tests.target", "tests.surface");
        }
        output.SetAsset(new ExtensionDependentAsset());
        return output.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken);
    }
}
