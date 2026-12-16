using Inno.Scene.Layers;

namespace Inno.Editor.Scene;

/// <summary>
/// Assigns any combination of built-in metadata fields on one exact scene or object.
/// </summary>
/// <param name="target">
/// The snapshot supplying the target and the expected values.
/// </param>
/// <param name="name">
/// The nonblank display name to assign, or null to leave it unchanged.
/// </param>
/// <param name="tag">
/// The nonblank object tag to assign, or null to leave it unchanged.
/// </param>
/// <param name="layer">
/// The object layer to assign, or null to leave it unchanged.
/// </param>
public sealed record SceneMetadataAssignment(
    SceneObjectSnapshot target,
    string? name = null,
    string? tag = null,
    GameLayer? layer = null
) {
    internal bool? active { get; init; }
}
