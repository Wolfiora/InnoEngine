using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Editor.Assets;

internal sealed class AssetReferenceChoices
{
    internal IReadOnlyList<AssetReferenceChoice> Read(
        AssetPipeline pipeline,
        AssetDeploymentScope scope,
        Predicate<Type> matches,
        string? contract = null
    ) {
        HashSet<Guid> scriptTypes = contract is null ? [] : pipeline.dataTypes
            .Where(type => type.referenceContracts.Contains(contract))
            .Select(type => type.id)
            .ToHashSet();
        ScopedAssetLookup scoped = pipeline.ForScope(scope);
        List<AssetReferenceChoice> choices = [];
        foreach (AssetFileEntry entry in pipeline.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (!scoped.CanAccess(path) || !pipeline.TryGetInfo(path, out AssetInfo? info)
                || info is null || info.persistentID == Guid.Empty
            ) {
                continue;
            }
            if (info.status == AssetImportStatus.Imported && info.stableAssetTypeID != Guid.Empty
                && (scriptTypes.Contains(info.stableAssetTypeID)
                    || pipeline.TryGetAssetType(path, out Type? assetType) && assetType is not null && matches(assetType))
            ) {
                choices.Add(new AssetReferenceChoice(path, info.persistentID, path.ToString(), DataAssetReferences.Format(info)));
            }
            foreach (AssetChildInfo child in scoped.GetChildren(info.persistentID))
            {
                if (!pipeline.TryGetInfo(child.persistentID, out AssetInfo? childInfo) || childInfo?.status != AssetImportStatus.Imported)
                {
                    continue;
                }
                if (scriptTypes.Contains(child.stableTypeID)
                    || pipeline.TryGetAssetType(child.persistentID, out Type? childType) && childType is not null && matches(childType)
                ) {
                    choices.Add(
                        new AssetReferenceChoice(
                            path,
                            child.persistentID,
                            $"{path} › {child.presentation.displayName}",
                            DataAssetReferences.Format(child.persistentID, child.stableTypeID)
                        )
                    );
                }
            }
        }
        return choices;
    }
}
