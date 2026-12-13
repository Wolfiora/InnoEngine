namespace Inno.Input;

/// <summary>
/// Exposes the current immutable input snapshot to runtime systems and scripts.
/// </summary>
public interface IInputService
{
    /// <summary>
    /// Gets the snapshot captured at the current frame boundary.
    /// </summary>
    InputSnapshot snapshot { get; }

    /// <summary>
    /// Reads the current action frame from this input service.
    /// </summary>
    /// <returns>
    /// The current action frame, or an empty frame for a raw-only service.
    /// </returns>
    internal InputActionFrame ReadActions()
        => this is IInputActionService service ? service.actions : InputActionFrame.empty;

    /// <summary>
    /// Requests a map state change for the next frame when action mapping is available.
    /// </summary>
    /// <param name="mapID">
    /// The case-sensitive map ID.
    /// </param>
    /// <param name="enabled">
    /// Whether the map should participate.
    /// </param>
    /// <returns>
    /// Whether the service declared the map and accepted the change.
    /// </returns>
    internal bool TrySetActionMapEnabled(
        string mapID,
        bool enabled
    ) => this is IInputActionService service && service.SetActionMapEnabled(mapID, enabled);
}
