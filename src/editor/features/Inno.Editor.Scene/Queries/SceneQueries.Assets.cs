using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Settings;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    /// <summary>
    /// Captures cataloged assets in source-path order without loading them or changing History.
    /// </summary>
    /// <param name="offset">
    /// Non-negative number of assets to skip.
    /// </param>
    /// <param name="count">
    /// Maximum page size, from one through one thousand.
    /// </param>
    /// <returns>
    /// Owned asset identities with property reference tokens and, for live scene assets, a separate opening target.
    /// Directories, uncataloged sources and types outside the current type generation are omitted.
    /// </returns>
    public IReadOnlyList<SceneAssetSnapshot> GetAssets(
        int offset = 0,
        int count = 100
    ) {
        using IDisposable operation = EnterQuery(offset, count);
        AssetPipeline assets = m_workspace.pipeline;
        ProjectID projectID = m_workspace.projectID;
        List<SceneAssetSnapshot> captured = [];
        foreach (AssetFileEntry entry in assets.GetFileSystemEntries(includeDirectories: false)
            .OrderBy(static entry => entry.assetPath.ToString(), StringComparer.Ordinal)
        ) {
            if (!assets.TryGetPersistentID(entry.assetPath, out Guid persistentID) || persistentID == Guid.Empty
                || !assets.TryGetAssetType(entry.assetPath, out Type? type) || type is null
                || !m_workspace.types.TryGetTypeRef(type, out TypeRef typeRef)
            ) {
                continue;
            }
            EditorObjectReference? target = (type == typeof(SceneAsset) || type == typeof(PrefabAsset))
                                            && entry.identity.runtimeIdentity.HasValue
                                            ? EditorObjectReference.Capture(entry)
                                            : null;
            captured.Add(
                new SceneAssetSnapshot(
                    projectID,
                    entry.assetPath.ToString(),
                    persistentID,
                    typeRef.stableID,
                    type.FullName ?? type.Name,
                    ScenePropertyReferences.FormatAsset(persistentID, typeRef.stableID),
                    type == typeof(SceneAsset) ? target : null,
                    type == typeof(PrefabAsset) ? target : null
                )
            );
        }
        return Array.AsReadOnly(captured.Skip(offset).Take(count).ToArray());
    }
}
