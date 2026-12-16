using System;

namespace Inno.Scene;

/// <summary>
/// Describes a GameObject's placement without retaining any live objects.
/// </summary>
/// <param name="sceneID">
/// The containing scene's persistent identity.
/// </param>
/// <param name="objectID">
/// The moved GameObject's persistent identity.
/// </param>
/// <param name="parentID">
/// The parent GameObject's persistent identity, or null for a scene root.
/// </param>
/// <param name="siblingIndex">
/// The zero-based position among the children of this parent or the roots of this scene.
/// </param>
public readonly record struct SceneObjectPlacement(
    Guid sceneID,
    Guid objectID,
    Guid? parentID,
    int siblingIndex
);
