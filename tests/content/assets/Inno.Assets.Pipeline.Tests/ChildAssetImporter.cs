using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Assets.Pipeline.Tests;

[AssetImporter("inno.tests.children")]
internal sealed class ChildAssetImporter : AssetImporter<MutableAsset>
{
    private static readonly Guid CHILD_ID = new("7669acfc-dfba-455f-a184-a8926de03e44");

    public override IReadOnlyList<string> supportedExtensions { get; } = [".childasset"];

    protected override ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<MutableAsset> output,
        CancellationToken cancellationToken
    ) {
        string value = context.ReadUtf8Text();
        output.SetAsset(new MutableAsset { value = value });
        if (value != "removed")
        {
            output.children.Add(CHILD_ID, new MutableAsset { value = $"child:{value}" }, new AssetChildPresentation(value));
        }
        if (value == "duplicate")
        {
            output.children.Add(CHILD_ID, new MutableAsset { value = "second" }, new AssetChildPresentation("Second"));
        }
        return output.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken);
    }
}
