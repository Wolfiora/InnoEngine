namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies an input event delivered by the Scene viewport.
/// </summary>
public enum EditorSceneInputPhase
{
    /// <summary>
    /// A pointer entered the viewport.
    /// </summary>
    Enter,
    /// <summary>
    /// A pointer left the viewport.
    /// </summary>
    Leave,
    /// <summary>
    /// An uncaptured pointer moved without a held button.
    /// </summary>
    Hover,
    /// <summary>
    /// A pointer moved during a button press or capture.
    /// </summary>
    Move,
    /// <summary>
    /// A pointer button or contact began.
    /// </summary>
    Down,
    /// <summary>
    /// A pointer button or contact ended.
    /// </summary>
    Up,
    /// <summary>
    /// The platform cancelled a pointer contact.
    /// </summary>
    Cancel,
    /// <summary>
    /// The pointer wheel was scrolled.
    /// </summary>
    Wheel,
    /// <summary>
    /// A physical key was pressed.
    /// </summary>
    KeyDown,
    /// <summary>
    /// A physical key was released.
    /// </summary>
    KeyUp
}
