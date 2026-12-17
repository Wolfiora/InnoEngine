using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Assets.Pipeline;

// Headless builds own their generation and can materialize a native type directly.
internal sealed class NativeAssetImport(NativeAssetImporter importer) : AssetImporter
{
    private readonly NativeAssetSourceSerialization m_codec = new();

    /// <inheritdoc/>
    public override Type targetAssetType => importer.assetType;

    /// <inheritdoc/>
    public override IReadOnlyList<string> supportedExtensions { get; } = [importer.extension];

    internal string fingerprint => $"{importer.GetType().Module.ModuleVersionId:D}:{importer.GetType().FullName}";

    internal override async ValueTask<AssetImportProduct> ImportInternalAsync(
        AssetImportContext context,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        AssetObject asset = m_codec.Import<AssetObject>(
            context.sourceBytes.Span,
            context.services,
            out IReadOnlyList<AssetDependency> dependencies
        );
        if (asset.GetType() != targetAssetType)
        {
            throw new InvalidDataException($"Source asset type does not match '{importerID}'.");
        }
        foreach (AssetDependency dependency in dependencies)
        {
            context.DependsOnAsset(dependency);
        }
        var writer = new AssetImportWriter<AssetObject>(context, importerID);
        try
        {
            if (importer is INativeAssetBaker baker)
            {
                Dictionary<Guid, AssetDependency> inputs = dependencies.ToDictionary(static item => item.persistentID);
                var outputs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                baker.Bake(asset, ReadSource, outputs);
                foreach ((string name, byte[] bytes) in outputs)
                {
                    await writer.WriteArtifactAsync(name, bytes, cancellationToken: cancellationToken).ConfigureAwait(false);
                }

                ReadOnlyMemory<byte> ReadSource(Guid id)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AssetDependency dependency = inputs[id];
                    AssetObject value = context.services.references.Resolve(
                        id,
                        dependency.type.stableID,
                        dependency.lastKnownPath,
                        typeof(AssetObject),
                        importerID
                    );
                    context.DependsOnArtifact(id);
                    return context.ReadSourceBytes(value.assetPath);
                }
            }
            writer.SetAsset(asset);
            await writer.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken).ConfigureAwait(false);
            return writer.Complete();
        }
        finally
        {
            writer.CloseChildren();
        }
    }

    internal override ValueTask<ReadOnlyMemory<byte>?> ExportInternalAsync(
        AssetExportContext context,
        AssetObject asset,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<ReadOnlyMemory<byte>?>(m_codec.Export(asset, context.services));
    }
}
