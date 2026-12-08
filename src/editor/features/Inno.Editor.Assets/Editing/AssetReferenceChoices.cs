using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Editor.Assets;

internal static class AssetReferenceChoices
{
    internal static IReadOnlyList<(AssetPath path, string token)> Read(
        AssetPipeline pipeline,
        AssetDeploymentScope scope,
        Predicate<Type> matches
    ) {
        ScopedAssetLookup scoped = pipeline.ForScope(scope);
        List<(AssetPath path, string token)> choices = [];
        foreach (AssetFileEntry entry in pipeline.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (scoped.CanAccess(path)
                && pipeline.TryGetInfo(path, out AssetInfo? info) && info is not null && info.stableAssetTypeID != Guid.Empty
                && pipeline.TryGetAssetType(path, out Type? assetType) && assetType is not null && matches(assetType)
            ) {
                choices.Add((path, DataAssetReferences.Format(info)));
            }
        }
        return choices;
    }
}
