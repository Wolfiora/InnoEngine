using Inno.Input;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Reports scalar components and activation flags for an action observed in Play.
/// </summary>
/// <param name="kind">
/// The action's declared value kind.
/// </param>
/// <param name="x">
/// The normalized horizontal component or scalar value.
/// </param>
/// <param name="y">
/// The normalized vertical component for a two-dimensional action.
/// </param>
/// <param name="pressed">
/// Whether the action became active during the frame.
/// </param>
/// <param name="released">
/// Whether the action became inactive during the frame.
/// </param>
public sealed record EditorInputActionReading(
    InputActionKind kind,
    float x,
    float y,
    bool pressed,
    bool released
);
