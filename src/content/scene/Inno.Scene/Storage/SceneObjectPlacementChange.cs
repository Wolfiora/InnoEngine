namespace Inno.Scene;

/// <summary>
/// Captures the previous and authoritative current placement of a moved root.
/// </summary>
/// <param name="before">
/// The placement before applying the move.
/// </param>
/// <param name="after">
/// The placement after applying the move.
/// </param>
public readonly record struct SceneObjectPlacementChange(
    SceneObjectPlacement before,
    SceneObjectPlacement after
);
