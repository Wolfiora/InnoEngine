using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Snapshot of one open native data asset.
/// </summary>
/// <param name="documentID">
/// The shared document identity.
/// </param>
/// <param name="revision">
/// The current draft revision.
/// </param>
/// <param name="path">
/// The mounted source path.
/// </param>
/// <param name="readOnly">
/// Whether the mounted source is read-only.
/// </param>
/// <param name="error">
/// The latest source diagnostic.
/// </param>
/// <param name="properties">
/// The properties available to the Inspector.
/// </param>
public sealed record DataAssetInspection(
    Guid documentID,
    Guid revision,
    AssetPath path,
    bool readOnly,
    string error,
    IReadOnlyList<DataAssetProperty> properties
) {
    private readonly WeakReference<Type>? m_assetType;

    /// <summary>
    /// Gets the draft's declared runtime type for Inspector extension matching, when available.
    /// </summary>
    [ScriptingApiIgnore]
    public Type? assetType
    {
        get => m_assetType is not null && m_assetType.TryGetTarget(out Type? type) ? type : null;
        init => m_assetType = value is null ? null : new WeakReference<Type>(value);
    }
}
