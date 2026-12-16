namespace Inno.Editor.Scene;

/// <summary>
/// Describes a placement relative to the exact addressed scene or GameObject.
/// </summary>
public enum ScenePlacement
{
    /// <summary>
    /// Move into the addressed scene or object's children.
    /// </summary>
    Inside,
    /// <summary>
    /// Move immediately before the addressed sibling.
    /// </summary>
    Before,
    /// <summary>
    /// Move immediately after the addressed sibling.
    /// </summary>
    After
}
