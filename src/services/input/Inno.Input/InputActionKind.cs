namespace Inno.Input;

/// <summary>
/// Determines the dimensions and normalization of an action.
/// </summary>
public enum InputActionKind
{
    /// <summary>
    /// A digital value that is zero or one.
    /// </summary>
    Button,
    /// <summary>
    /// A signed scalar on the X component in the range [-1, 1].
    /// </summary>
    Axis,
    /// <summary>
    /// A two-dimensional value clamped to the unit circle.
    /// </summary>
    Vector2
}
