using System;
using System.Collections.Generic;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetLoader
{
    private readonly AssetScopeRules m_assetScopeRules = new();

    internal string? FindScopeViolation(
        Guid persistentID,
        AssetPath path,
        AssetDeploymentScope scope
    ) => Execute(() =>
    {
        var visited = new HashSet<Guid>();
        return Visit(persistentID, path, scope);

        string? Visit(
            Guid id,
            AssetPath candidatePath,
            AssetDeploymentScope ownerScope
        ) {
            AssetRecord? record = id == Guid.Empty ? null : m_recordsByID.GetValueOrDefault(id);
            if (record is null && candidatePath.isValid && candidatePath.localPath.Length > 0)
            {
                record = FindRecordLocked(NormalizeAssetPath(candidatePath));
            }
            if (record is null)
            {
                return m_assetScopeRules.CanReference(ownerScope, m_assetScopeRules.ReadPathScope(candidatePath))
                       ? null
                       : candidatePath.ToString();
            }
            AssetDeploymentScope declared = (AssetDeploymentScope)record.meta.deploymentScope;
            AssetDeploymentScope target = m_assetScopeRules.GetEffectiveScope(new AssetPath(record.relativePath), declared);
            if (!m_assetScopeRules.CanReference(ownerScope, target))
            {
                return record.relativePath;
            }
            if (!visited.Add(record.persistentID))
            {
                return null;
            }
            if (record.meta.parentPersistentId != Guid.Empty
                && Visit(record.meta.parentPersistentId, default, target) is { } parentViolation
            ) {
                return parentViolation;
            }
            foreach (AssetDependencyData dependency in record.meta.runtimeDependencies)
            {
                string? violation = Visit(dependency.persistentId, new AssetPath(dependency.lastKnownPath), target);
                if (violation is not null)
                {
                    return violation;
                }
            }
            return null;
        }
    });
}
