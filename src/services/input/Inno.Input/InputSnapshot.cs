using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Input;
using Inno.Core.Mathematics;

namespace Inno.Input;

/// <summary>
/// Captures immutable keyboard and pointer state at one runtime frame boundary.
/// </summary>
public sealed class InputSnapshot
{
    private readonly FrozenSet<KeyCode> m_keysDown;
    private readonly FrozenSet<KeyCode> m_keysPressed;
    private readonly FrozenSet<KeyCode> m_keysReleased;
    private readonly FrozenSet<MouseButton> m_mouseButtonsDown;
    private readonly FrozenSet<MouseButton> m_mouseButtonsPressed;
    private readonly FrozenSet<MouseButton> m_mouseButtonsReleased;
    private readonly IReadOnlyList<string> m_textInput;

    /// <summary>
    /// Creates a complete immutable input snapshot.
    /// </summary>
    /// <param name="frameIndex">
    /// The runtime frame that owns the snapshot.
    /// </param>
    /// <param name="keysDown">
    /// Keys held at the frame boundary.
    /// </param>
    /// <param name="keysPressed">
    /// Keys newly pressed since the previous snapshot.
    /// </param>
    /// <param name="keysReleased">
    /// Keys newly released since the previous snapshot.
    /// </param>
    /// <param name="mouseButtonsDown">
    /// Pointer buttons held at the frame boundary.
    /// </param>
    /// <param name="mouseButtonsPressed">
    /// Pointer buttons newly pressed since the previous snapshot.
    /// </param>
    /// <param name="mouseButtonsReleased">
    /// Pointer buttons newly released since the previous snapshot.
    /// </param>
    /// <param name="mousePosition">
    /// Current pointer position in window coordinates.
    /// </param>
    /// <param name="mouseDelta">
    /// Pointer movement accumulated since the previous snapshot.
    /// </param>
    /// <param name="scrollDelta">
    /// Wheel movement accumulated since the previous snapshot.
    /// </param>
    /// <param name="modifiers">
    /// Active keyboard modifiers at the frame boundary.
    /// </param>
    /// <param name="textInput">
    /// Ordered Unicode text commits captured since the previous snapshot.
    /// </param>
    /// <param name="changes">
    /// Neutral transitions in their original delivery order.
    /// </param>
    /// <param name="composition">
    /// Active uncommitted input-method text, or null.
    /// </param>
    public InputSnapshot(
        long frameIndex,
        IEnumerable<KeyCode>? keysDown = null,
        IEnumerable<KeyCode>? keysPressed = null,
        IEnumerable<KeyCode>? keysReleased = null,
        IEnumerable<MouseButton>? mouseButtonsDown = null,
        IEnumerable<MouseButton>? mouseButtonsPressed = null,
        IEnumerable<MouseButton>? mouseButtonsReleased = null,
        Vector2 mousePosition = default,
        Vector2 mouseDelta = default,
        Vector2 scrollDelta = default,
        KeyModifier modifiers = KeyModifier.None,
        IEnumerable<string>? textInput = null,
        IEnumerable<InputChange>? changes = null,
        TextComposition? composition = null
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        this.frameIndex = frameIndex;
        m_keysDown = Copy(keysDown);
        m_keysPressed = Copy(keysPressed);
        m_keysReleased = Copy(keysReleased);
        m_mouseButtonsDown = Copy(mouseButtonsDown);
        m_mouseButtonsPressed = Copy(mouseButtonsPressed);
        m_mouseButtonsReleased = Copy(mouseButtonsReleased);
        m_textInput = Array.AsReadOnly(textInput?.Where(static value => !string.IsNullOrEmpty(value)).ToArray() ?? []);
        this.changes = Array.AsReadOnly(changes?.ToArray() ?? []);
        this.composition = composition;
        this.mousePosition = mousePosition;
        this.mouseDelta = mouseDelta;
        this.scrollDelta = scrollDelta;
        this.modifiers = modifiers;
    }

    /// <summary>
    /// Gets an empty initial snapshot.
    /// </summary>
    public static InputSnapshot empty { get; } = new(0);

    /// <summary>
    /// Gets the runtime frame that owns this snapshot.
    /// </summary>
    public long frameIndex { get; }

    /// <summary>
    /// Gets transitions in delivery order, including same-frame presses, releases and composition changes.
    /// </summary>
    public IReadOnlyList<InputChange> changes { get; }

    /// <summary>
    /// Gets uncommitted composition text at this frame boundary, or null when inactive.
    /// </summary>
    public TextComposition? composition { get; }

    /// <summary>
    /// Gets the current pointer position in window coordinates.
    /// </summary>
    public Vector2 mousePosition { get; }

    /// <summary>
    /// Gets pointer movement accumulated since the previous snapshot.
    /// </summary>
    public Vector2 mouseDelta { get; }

    /// <summary>
    /// Gets wheel movement accumulated since the previous snapshot.
    /// </summary>
    public Vector2 scrollDelta { get; }

    /// <summary>
    /// Gets the active keyboard modifier mask at this frame boundary.
    /// </summary>
    public KeyModifier modifiers { get; }

    /// <summary>
    /// Gets the ordered Unicode text commits captured during this frame.
    /// </summary>
    public IReadOnlyList<string> textInput => m_textInput;

    /// <summary>
    /// Gets the physical keys newly pressed during this frame.
    /// </summary>
    public IReadOnlyCollection<KeyCode> keysPressed => m_keysPressed;

    /// <summary>
    /// Gets the physical keys newly released during this frame.
    /// </summary>
    public IReadOnlyCollection<KeyCode> keysReleased => m_keysReleased;

    /// <summary>
    /// Gets the pointer buttons newly pressed during this frame.
    /// </summary>
    public IReadOnlyCollection<MouseButton> mouseButtonsPressed => m_mouseButtonsPressed;

    /// <summary>
    /// Gets the pointer buttons newly released during this frame.
    /// </summary>
    public IReadOnlyCollection<MouseButton> mouseButtonsReleased => m_mouseButtonsReleased;

    /// <summary>
    /// Gets the connected plugin devices at this frame boundary.
    /// </summary>
    public IReadOnlyList<InputDeviceState> devices { get; private set; } = [];

    /// <summary>
    /// Gets the ordered connection and control transitions since the previous capture.
    /// </summary>
    public IReadOnlyList<InputDeviceChange> deviceChanges { get; private set; } = [];

    /// <summary>
    /// Determines whether a key is currently held.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key is held.
    /// </returns>
    public bool IsKeyDown(KeyCode key) => m_keysDown.Contains(key);

    /// <summary>
    /// Determines whether a key was newly pressed during this frame.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key transitioned to down.
    /// </returns>
    public bool WasKeyPressed(KeyCode key) => m_keysPressed.Contains(key);

    /// <summary>
    /// Determines whether a key was newly released during this frame.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key transitioned to up.
    /// </returns>
    public bool WasKeyReleased(KeyCode key) => m_keysReleased.Contains(key);

    /// <summary>
    /// Determines whether a pointer button is currently held.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button is held.
    /// </returns>
    public bool IsMouseButtonDown(MouseButton button) => m_mouseButtonsDown.Contains(button);

    /// <summary>
    /// Determines whether a pointer button was newly pressed during this frame.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button transitioned to down.
    /// </returns>
    public bool WasMouseButtonPressed(MouseButton button) => m_mouseButtonsPressed.Contains(button);

    /// <summary>
    /// Determines whether a pointer button was newly released during this frame.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button transitioned to up.
    /// </returns>
    public bool WasMouseButtonReleased(MouseButton button) => m_mouseButtonsReleased.Contains(button);

    /// <summary>
    /// Combines this backend capture with independently owned device input from the same frame.
    /// </summary>
    /// <param name="states">
    /// Immutable states of currently connected devices.
    /// </param>
    /// <param name="changes">
    /// Ordered device transitions to freeze.
    /// </param>
    /// <returns>
    /// An independent snapshot sharing the frozen keyboard and pointer capture.
    /// </returns>
    public InputSnapshot WithDevices(
        IEnumerable<InputDeviceState> states,
        IEnumerable<InputDeviceChange> changes
    ) {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(changes);
        InputSnapshot result = (InputSnapshot)MemberwiseClone();
        result.devices = Array.AsReadOnly(states.ToArray());
        result.deviceChanges = Array.AsReadOnly(changes.ToArray());
        return result;
    }

    private static FrozenSet<TValue> Copy<TValue>(IEnumerable<TValue>? values)
        where TValue : struct, Enum
            => values is null ? FrozenSet<TValue>.Empty : values.ToFrozenSet();
}
