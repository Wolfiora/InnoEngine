using Inno.Core.Mathematics;

namespace Inno.Input;

/// <summary>
/// Contains an action's final value and aggregate edges from one evaluation frame.
/// </summary>
/// <param name="kind">
/// Output shape declared by the action.
/// </param>
/// <param name="value">
/// Final normalized value. Buttons are zero or one on X, while scalar axes use signed X.
/// </param>
/// <param name="pressed">
/// Whether the action became active at least once during the frame.
/// </param>
/// <param name="released">
/// Whether the action became inactive at least once during the frame.
/// </param>
public readonly record struct InputActionState(
    InputActionKind kind,
    Vector2 value,
    bool pressed,
    bool released
) {
    /// <summary>
    /// Gets whether the action's final normalized value is nonzero.
    /// </summary>
    public bool active => value != Vector2.ZERO;
}
