using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Editor.Assets;

internal sealed class AssetReferenceChoices
{
    private readonly AssetReferenceFormatter m_assetReferenceFormatter = new();

    internal IReadOnlyList<AssetReferenceChoice> Read(
        AssetPipeline pipeline,
        AssetDeploymentScope scope,
        Predicate<Type> matches
    ) {
        ScopedAssetLookup scoped = pipeline.ForScope(scope);
        List<AssetReferenceChoice> choices = [];
        foreach (AssetFileEntry entry in pipeline.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (!scoped.CanAccess(path) || !pipeline.TryGetInfo(path, out AssetInfo? info) || info is null)
            {
                continue;
            }
            if (info.stableAssetTypeID != Guid.Empty
                && pipeline.TryGetAssetType(path, out Type? assetType) && assetType is not null && matches(assetType)
            ) {
                choices.Add(new AssetReferenceChoice(path, info.persistentID, path.ToString(), m_assetReferenceFormatter.Format(info)));
            }
            foreach (AssetChildInfo child in scoped.GetChildren(info.persistentID))
            {
                if (pipeline.TryGetAssetType(child.persistentID, out Type? childType) && childType is not null && matches(childType))
                {
                    choices.Add(
                        new AssetReferenceChoice(
                            path,
                            child.persistentID,
                            $"{path} › {child.presentation.displayName}",
                            m_assetReferenceFormatter.Format(child.persistentID, child.stableTypeID)
                        )
                    );
                }
            }
        }
        return choices;
    }
}
