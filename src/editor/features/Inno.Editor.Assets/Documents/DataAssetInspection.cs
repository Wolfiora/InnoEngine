using System;
using System.Collections.Generic;
using Inno.Assets;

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
);
