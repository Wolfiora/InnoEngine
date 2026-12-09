using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Extensibility.Modules;

namespace Inno.Assets.Pipeline.Importers;

[AssetImporter("inno.assets.data")]
internal sealed class DataAssetImporter : AssetImporter<AssetObject>
{
    /// <inheritdoc/>
    public override IReadOnlyList<string> supportedExtensions { get; } = [".iasset"];

    /// <inheritdoc/>
    protected override ValueTask ImportAsync(
        AssetImportContext context,
        AssetImportWriter<AssetObject> output,
        CancellationToken cancellationToken
    ) {
        AssetObject asset = NativeAssetSourceSerialization.Import<AssetObject>(
            context.sourceBytes.Span,
            context.services,
            out IReadOnlyList<AssetDependency> dependencies
        );
        Assembly assembly = asset.GetType().Assembly;
        AssetDeploymentScope scope = AssetScopeRules.ReadPathScope(context.assetPath);
        AssetDeploymentScope typeScope = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(static metadata => metadata.Key == "Inno.ScriptScope" && metadata.Value == "Tests")
                                         ? AssetDeploymentScope.Tests
                                         : assembly.TryGetInnoAssemblyClassification(out _, out AssemblyScope classification)
                                           && classification == AssemblyScope.Editor
                                           ? AssetDeploymentScope.AuthoringOnly
                                           : AssetDeploymentScope.Runtime;
        if (!AssetScopeRules.CanReference(scope, typeScope))
        {
            throw new InvalidOperationException(
                $"Asset '{context.assetPath}' has {scope} scope but its type '{asset.GetType().FullName}' requires {typeScope}."
            );
        }
        foreach (AssetDependency dependency in dependencies)
        {
            output.DependsOnAsset(dependency);
        }
        output.SetAsset(asset);
        if (scope != AssetDeploymentScope.Runtime)
        {
            output.SetDeploymentScope(scope);
            return ValueTask.CompletedTask;
        }
        return output.WriteArtifactAsync("runtime", context.sourceBytes, cancellationToken: cancellationToken);
    }

    /// <inheritdoc/>
    protected override ValueTask<ReadOnlyMemory<byte>?> ExportAsync(
        AssetExportContext context,
        AssetObject asset,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<ReadOnlyMemory<byte>?>(NativeAssetSourceSerialization.Export(asset, context.services));
}
