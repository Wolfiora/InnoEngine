using Inno.Core.Input;

namespace Inno.Core.Events;

/// <summary>
/// Raised when a key is released.
/// </summary>
/// <param name="windowID">
/// The window id used to initialize this instance.
/// </param>
/// <param name="key">
/// The key used to initialize this instance.
/// </param>
/// <param name="modifiers">
/// The modifiers used to initialize this instance.
/// </param>
/// <param name="isTextInput">
/// Whether this key belongs to input-method composition and must not activate gameplay or shortcuts.
/// </param>
public sealed class KeyReleasedEvent(
    uint windowID,
    KeyCode key,
    KeyModifier modifiers = KeyModifier.None,
    bool isTextInput = false
) : KeyEvent(windowID, key, modifiers, isTextInput);
