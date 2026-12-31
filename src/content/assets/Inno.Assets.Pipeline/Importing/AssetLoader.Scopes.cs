using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetLoader
{
    private readonly AssetScopeRules m_assetScopeRules = new();

    internal Func<Guid, string, AuthoringDependency?> CaptureAuthoringInputs(Func<AssetDeploymentScope, bool> visible)
        => Execute<Func<Guid, string, AuthoringDependency?>>(() =>
        {
            var byID = new Dictionary<Guid, AuthoringDependency>();
            var byPath = new Dictionary<string, AuthoringDependency>(StringComparer.OrdinalIgnoreCase);
            foreach (AssetRecord record in m_recordsByID.Values)
            {
                AssetMeta meta = record.meta;
                if (meta.isDirectory || meta.isTombstone || meta.importStatus != (int)AssetImportStatus.Imported)
                {
                    continue;
                }
                AssetPath path = AssetPath.Parse(record.relativePath);
                AssetDeploymentScope scope = ReferenceScope(path, (AssetDeploymentScope)meta.deploymentScope);
                if (!visible(scope) || FindScopeViolationLocked(record.persistentID, path, scope) is not null)
                {
                    continue;
                }
                var input = new AuthoringDependency(
                    record.persistentID,
                    record.stableTypeID,
                    record.relativePath,
                    meta.assetStateBytes
                );
                byID.Add(record.persistentID, input);
                if (meta.parentPersistentId == Guid.Empty)
                {
                    byPath.Add(record.relativePath, input);
                }
            }
            // Imports replace state buffers. Retain this revision and copy only requested properties.
            return (
                id,
                path
            ) =>
            {
                AuthoringDependency? input = id == Guid.Empty ? byPath.GetValueOrDefault(path) : byID.GetValueOrDefault(id);
                return input is null ? null : input with { properties = input.properties.AsSpan().ToArray() };
            };
        });

    internal string? FindScopeViolation(
        Guid persistentID,
        AssetPath path,
        AssetDeploymentScope scope
    ) => Execute(() => FindScopeViolationLocked(persistentID, path, scope));

    private AssetDeploymentScope ReferenceScope(
        AssetPath path,
        AssetDeploymentScope declared
    ) {
        AssetDeploymentScope scope = m_assetScopeRules.GetEffectiveScope(path, declared);
        // Sample copies retain their import format but are absent from the Player catalog.
        return scope == AssetDeploymentScope.Runtime && m_assetSample.IsRuntimeExcluded(path, isDirectory: false)
               ? AssetDeploymentScope.AuthoringOnly
               : scope;
    }

    private string? FindScopeViolationLocked(
        Guid persistentID,
        AssetPath path,
        AssetDeploymentScope scope
    ) {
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
            AssetPath path = record is null ? candidatePath : AssetPath.Parse(record.relativePath);
            if (m_assetSample.Contains(path, isDirectory: false))
            {
                return path.ToString();
            }
            AssetDeploymentScope declared = record is null
                                            ? AssetDeploymentScope.Runtime
                                            : (AssetDeploymentScope)record.meta.deploymentScope;
            AssetDeploymentScope target = ReferenceScope(path, declared);
            if (!AssetScopeRules.CanReference(ownerScope, target))
            {
                return path.ToString();
            }
            if (record is null || !visited.Add(record.persistentID))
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
                string? violation = Visit(dependency.persistentId, AssetPath.Parse(dependency.lastKnownPath), target);
                if (violation is not null)
                {
                    return violation;
                }
            }
            return null;
        }
    }
}
