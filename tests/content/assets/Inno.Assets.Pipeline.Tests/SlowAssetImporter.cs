using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Assets.Pipeline.Tests;

[AssetImporter("inno.tests.slow")]
internal sealed class SlowAssetImporter : AssetImporter<SlowAsset>
{
    public override IReadOnlyList<string> supportedExtensions { get; } = [".slowasset"];

    internal Action? onImport { get; set; }

    protected override ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<SlowAsset> output,
        CancellationToken cancellationToken
    ) {
        if (onImport is null) throw new InvalidOperationException("The import gate was not supplied.");
        onImport();
        output.SetAsset(new SlowAsset { value = context.ReadUtf8Text() });
        return output.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken);
    }
}
