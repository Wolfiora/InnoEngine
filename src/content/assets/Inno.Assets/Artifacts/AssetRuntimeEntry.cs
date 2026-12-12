using System;

namespace Inno.Assets;

/// <summary>
/// Identifies an asset included in a runtime export and the authoring artifact that produced it.
/// </summary>
/// <param name="path">
/// Source path of the primary asset or its owning source for a child.
/// </param>
/// <param name="persistentID">
/// Persistent identity of the exported asset.
/// </param>
/// <param name="stableTypeID">
/// Stable type identity of the exported asset.
/// </param>
/// <param name="sourceArtifact">
/// Immutable artifact key from which the runtime bundle was projected.
/// </param>
public readonly record struct AssetRuntimeEntry(
    AssetPath path,
    Guid persistentID,
    Guid stableTypeID,
    AssetArtifactKey sourceArtifact
);
