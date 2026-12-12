using System;
using Inno.Core.Input;
using Inno.Core.Mathematics;

namespace Inno.Input;

/// <summary>
/// Provides script-friendly access to the current frame's input snapshot.
/// </summary>
public static class Input
{
    /// <summary>
    /// Gets the complete immutable current-frame snapshot.
    /// </summary>
    public static InputSnapshot snapshot => InputExecutionContext.current.snapshot;

    /// <summary>
    /// Gets the action values and ordered activation edges evaluated for the current runtime frame.
    /// A host that only supplies raw input has no action frame.
    /// </summary>
    public static InputActionFrame actions
        => InputExecutionContext.current is IInputActionService service ? service.actions : InputActionFrame.empty;

    /// <summary>
    /// Gets the current pointer position in window coordinates.
    /// </summary>
    public static Vector2 mousePosition => snapshot.mousePosition;

    /// <summary>
    /// Gets pointer movement accumulated during this frame.
    /// </summary>
    public static Vector2 mouseDelta => snapshot.mouseDelta;

    /// <summary>
    /// Gets wheel movement accumulated during this frame.
    /// </summary>
    public static Vector2 scrollDelta => snapshot.scrollDelta;

    /// <summary>
    /// Sets whether a map is evaluated beginning with the next runtime frame.
    /// </summary>
    /// <param name="mapID">
    /// The stable, case-sensitive ID of an authored map.
    /// </param>
    /// <param name="enabled">
    /// Whether the map participates in input evaluation.
    /// </param>
    /// <returns>
    /// Whether the host supplies an action service and the active profile declared the map.
    /// </returns>
    public static bool SetActionMapEnabled(
        string mapID,
        bool enabled
    ) => InputExecutionContext.current is IInputActionService service && service.SetActionMapEnabled(mapID, enabled);

    /// <summary>
    /// Requests text entry for a text control in the current session. Dispose the returned request
    /// when the control or its owning plugin retires; update its caret when layout changes.
    /// The host handles focus and platform activation. Unsupported hosts fail explicitly.
    /// </summary>
    /// <param name="area">
    /// The caret rectangle in logical input-surface coordinates.
    /// </param>
    /// <returns>
    /// A caller-owned text-entry request.
    /// </returns>
    public static TextInputSession BeginTextInput(TextInputArea area)
        => InputExecutionContext.current is ITextInputService service
           ? service.BeginTextInput(area)
           : throw new NotSupportedException("The selected input service does not support text entry.");

    /// <summary>
    /// Connects a plugin device to the currently executing input session.
    /// </summary>
    /// <param name="typeID">
    /// A stable device protocol identifier.
    /// </param>
    /// <returns>
    /// A provider-owned connection that must retire with its device or plugin.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// The selected input service cannot accept plugin devices.
    /// </exception>
    public static InputDeviceConnection ConnectDevice(string typeID)
        => InputExecutionContext.current is IInputDeviceSource source
           ? source.ConnectDevice(typeID)
           : throw new NotSupportedException("The selected input service does not admit device connections.");

    /// <summary>
    /// Determines whether a key is currently held.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key is held.
    /// </returns>
    public static bool IsKeyDown(KeyCode key) => snapshot.IsKeyDown(key);

    /// <summary>
    /// Determines whether a key was newly pressed this frame.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key transitioned to down.
    /// </returns>
    public static bool WasKeyPressed(KeyCode key) => snapshot.WasKeyPressed(key);

    /// <summary>
    /// Determines whether a key was newly released this frame.
    /// </summary>
    /// <param name="key">
    /// The backend-neutral physical key.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the key transitioned to up.
    /// </returns>
    public static bool WasKeyReleased(KeyCode key) => snapshot.WasKeyReleased(key);

    /// <summary>
    /// Determines whether a pointer button is currently held.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button is held.
    /// </returns>
    public static bool IsMouseButtonDown(MouseButton button) => snapshot.IsMouseButtonDown(button);

    /// <summary>
    /// Determines whether a pointer button was newly pressed this frame.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button transitioned to down.
    /// </returns>
    public static bool WasMouseButtonPressed(MouseButton button) => snapshot.WasMouseButtonPressed(button);

    /// <summary>
    /// Determines whether a pointer button was newly released this frame.
    /// </summary>
    /// <param name="button">
    /// The backend-neutral pointer button.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the button transitioned to up.
    /// </returns>
    public static bool WasMouseButtonReleased(MouseButton button) => snapshot.WasMouseButtonReleased(button);
}
