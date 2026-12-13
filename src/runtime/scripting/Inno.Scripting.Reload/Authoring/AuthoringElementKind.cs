namespace Inno.Scripting.Reload;

/// <summary>
/// Identifies a scene contribution without exposing the worker's type.
/// </summary>
public enum AuthoringElementKind
{
    /// <summary>
    /// The declaration has no scene representation.
    /// </summary>
    None,
    /// <summary>
    /// A component attached to a game object.
    /// </summary>
    Component,
    /// <summary>
    /// A system owned by a scene.
    /// </summary>
    System
}
