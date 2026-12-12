namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies the buttons pressed in a viewport pointer sample.
/// </summary>
[System.Flags]
public enum EditorScenePointerButtons
{
    /// <summary>
    /// No buttons.
    /// </summary>
    None = 0,
    /// <summary>
    /// The primary mouse button or pointer contact.
    /// </summary>
    Left = 1,
    /// <summary>
    /// The secondary mouse button.
    /// </summary>
    Right = 2,
    /// <summary>
    /// The middle mouse button.
    /// </summary>
    Middle = 4,
    /// <summary>
    /// The first auxiliary mouse button.
    /// </summary>
    XButton1 = 8,
    /// <summary>
    /// The second auxiliary mouse button.
    /// </summary>
    XButton2 = 16
}
