using Inno.Core.Input;
using Inno.Core.Mathematics;

namespace Inno.Input;

/// <summary>
/// One neutral transition in delivery order. Retained values do not hold event handlers or platform buffers.
/// Key and button fields apply to their respective kinds; position holds movement or wheel values.
/// Composition values apply to composition changes; text applies to committed text.
/// </summary>
/// <param name="kind">
/// The transition kind.
/// </param>
/// <param name="key">
/// The physical key, when applicable.
/// </param>
/// <param name="button">
/// The pointer button, when applicable.
/// </param>
/// <param name="position">
/// Pointer coordinates for movement and button changes, or wheel delta for scrolling.
/// </param>
/// <param name="modifiers">
/// Physical modifiers at the transition.
/// </param>
/// <param name="text">
/// Committed text, when applicable.
/// </param>
/// <param name="composition">
/// Uncommitted text for composition start or update.
/// </param>
/// <param name="repeat">
/// Whether a key press is an auto-repeat.
/// </param>
public readonly record struct InputChange(
    InputChangeKind kind,
    KeyCode key = default,
    MouseButton button = default,
    Vector2 position = default,
    KeyModifier modifiers = default,
    string? text = null,
    TextComposition? composition = null,
    bool repeat = false
);

/// <summary>
/// Identifies ordered keyboard, pointer and text transitions.
/// </summary>
public enum InputChangeKind
{
    /// <summary>
    /// A physical key became pressed or repeated.
    /// </summary>
    KeyPressed,
    /// <summary>
    /// A physical key was released.
    /// </summary>
    KeyReleased,
    /// <summary>
    /// A pointer button became pressed.
    /// </summary>
    ButtonPressed,
    /// <summary>
    /// A pointer button was released.
    /// </summary>
    ButtonReleased,
    /// <summary>
    /// The pointer moved.
    /// </summary>
    PointerMoved,
    /// <summary>
    /// The wheel moved.
    /// </summary>
    Scrolled,
    /// <summary>
    /// An input method started composing text.
    /// </summary>
    CompositionStarted,
    /// <summary>
    /// An active input-method composition changed.
    /// </summary>
    CompositionUpdated,
    /// <summary>
    /// The active composition ended without committing text.
    /// </summary>
    CompositionCancelled,
    /// <summary>
    /// Unicode text was committed, ending any current composition.
    /// </summary>
    TextCommitted,
    /// <summary>
    /// Focus was lost; held input and composition were cleared.
    /// </summary>
    FocusLost
}
