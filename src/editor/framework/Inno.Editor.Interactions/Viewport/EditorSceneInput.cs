using Inno.Core.Input;
using Inno.Core.Mathematics;

namespace Inno.Editor.Interactions;

/// <summary>
/// A platform-neutral input sample delivered to a Scene viewport.
/// </summary>
/// <param name="phase">
/// The input lifecycle phase.
/// </param>
/// <param name="position">
/// The position in viewport-local logical pixels.
/// </param>
/// <param name="pointerID">
/// The platform pointer identity for a pointer event.
/// </param>
/// <param name="device">
/// The pointer device for a pointer event.
/// </param>
/// <param name="changedButton">
/// The changed mouse button, if any.
/// </param>
/// <param name="buttons">
/// The currently held pointer buttons.
/// </param>
/// <param name="wheel">
/// The horizontal and vertical wheel deltas.
/// </param>
/// <param name="key">
/// The physical key for a keyboard event.
/// </param>
/// <param name="modifiers">
/// The current keyboard modifiers.
/// </param>
/// <param name="repeat">
/// Whether this is a repeated key press.
/// </param>
public readonly record struct EditorSceneInput(
    EditorSceneInputPhase phase,
    Vector2 position = default,
    int pointerID = 0,
    EditorScenePointerDevice device = default,
    MouseButton? changedButton = null,
    EditorScenePointerButtons buttons = default,
    Vector2 wheel = default,
    KeyCode key = default,
    KeyModifier modifiers = default,
    bool repeat = false
);
