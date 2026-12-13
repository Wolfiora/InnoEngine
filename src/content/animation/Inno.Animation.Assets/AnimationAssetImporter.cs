using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Extensibility.Types;

namespace Inno.Animation.Assets;

[AssetImporter("inno.animation.document")]
[StableTypeID("ee2874cb-12eb-4351-87e6-a31fb6dc29bd")]
internal sealed class AnimationAssetImporter : AssetImporter<AnimationAsset>
{
    private readonly NativeAssetSourceSerialization m_nativeAssetSourceSerialization = new();

    /// <inheritdoc/>
    public override IReadOnlyList<string> supportedExtensions { get; } = [AnimationAsset.SOURCE_EXTENSION];

    /// <inheritdoc/>
    protected override async ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<AnimationAsset> output,
        CancellationToken cancellationToken
    ) {
        AnimationAsset asset = m_nativeAssetSourceSerialization.Import<AnimationAsset>(
            context.sourceBytes.Span,
            context.services,
            out IReadOnlyList<AssetDependency> dependencies
        );
        asset.Validate();
        foreach (AssetDependency dependency in dependencies)
        {
            output.DependsOnAsset(dependency);
        }
        output.SetAsset(asset);
        await output.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override ValueTask<ReadOnlyMemory<byte>?> ExportAsync(
        AssetExportContext context,
        AnimationAsset asset,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        asset.Validate();
        return ValueTask.FromResult<ReadOnlyMemory<byte>?>(m_nativeAssetSourceSerialization.Export(asset, context.services));
    }
}
