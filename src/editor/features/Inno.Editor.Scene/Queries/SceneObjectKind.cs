namespace Inno.Editor.Scene;

/// <summary>
/// Identifies the scene-owned role represented by a neutral query result.
/// </summary>
public enum SceneObjectKind
{
    /// <summary>
    /// A loaded scene document.
    /// </summary>
    Scene,
    /// <summary>
    /// An object in a scene hierarchy.
    /// </summary>
    Object,
    /// <summary>
    /// A component attached to an object.
    /// </summary>
    Component,
    /// <summary>
    /// A system owned by a scene.
    /// </summary>
    System
}
