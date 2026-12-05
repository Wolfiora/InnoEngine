namespace Inno.Editor.PlayMode;

/// <summary>
/// Selects the virtual device event injected into a runtime world.
/// </summary>
public enum EditorRuntimeInputKind
{
    /// <summary>
    /// Presses <see cref="EditorRuntimeInput.key"/>.
    /// </summary>
    KeyDown,
    /// <summary>
    /// Releases <see cref="EditorRuntimeInput.key"/>.
    /// </summary>
    KeyUp,
    /// <summary>
    /// Moves the pointer to <see cref="EditorRuntimeInput.x"/> and <see cref="EditorRuntimeInput.y"/> in viewport pixels.
    /// </summary>
    PointerMove,
    /// <summary>
    /// Presses <see cref="EditorRuntimeInput.button"/>.
    /// </summary>
    PointerDown,
    /// <summary>
    /// Releases <see cref="EditorRuntimeInput.button"/>.
    /// </summary>
    PointerUp,
    /// <summary>
    /// Scrolls by <see cref="EditorRuntimeInput.x"/> and <see cref="EditorRuntimeInput.y"/>.
    /// </summary>
    Scroll,
    /// <summary>
    /// Commits <see cref="EditorRuntimeInput.text"/> to the active text-entry request.
    /// </summary>
    Text,
    /// <summary>
    /// Connects the virtual gamepad <see cref="EditorRuntimeInput.gamepad"/>.
    /// </summary>
    GamepadConnect,
    /// <summary>
    /// Sets <see cref="EditorRuntimeInput.control"/> of a connected gamepad to <see cref="EditorRuntimeInput.value"/>.
    /// </summary>
    GamepadValue,
    /// <summary>
    /// Disconnects the virtual gamepad <see cref="EditorRuntimeInput.gamepad"/>.
    /// </summary>
    GamepadDisconnect,
    /// <summary>
    /// Acquires exclusive virtual focus for the target session.
    /// </summary>
    FocusAcquire,
    /// <summary>
    /// Releases virtual focus held by the calling client.
    /// </summary>
    FocusRelease
}
