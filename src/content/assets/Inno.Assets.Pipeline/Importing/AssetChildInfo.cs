using System;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Describes a published child asset attached to a source without treating the child as a file.
/// </summary>
/// <param name="persistentID">
/// The persistent identity used to load or reference the child.
/// </param>
/// <param name="parentID">
/// The persistent identity of the primary source asset.
/// </param>
/// <param name="sourcePath">
/// The current path of the source that owns the child.
/// </param>
/// <param name="stableTypeID">
/// The stable type identity of the child, not the source asset.
/// </param>
/// <param name="presentation">
/// The child's presentation metadata.
/// </param>
public readonly record struct AssetChildInfo(
    Guid persistentID,
    Guid parentID,
    AssetPath sourcePath,
    Guid stableTypeID,
    AssetChildPresentation presentation
);
