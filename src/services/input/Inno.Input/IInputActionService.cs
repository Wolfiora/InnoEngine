namespace Inno.Input;

/// <summary>
/// Exposes the optional per-session action mapping service alongside raw input.
/// </summary>
public interface IInputActionService : IInputService
{
    /// <summary>
    /// Gets the actions evaluated from the current raw frame after host delivery decisions.
    /// </summary>
    InputActionFrame actions { get; }

    /// <summary>
    /// Changes whether a declared map participates starting at the next frame boundary.
    /// </summary>
    /// <param name="mapID">
    /// The case-sensitive map ID declared in the installed profile.
    /// </param>
    /// <param name="enabled">
    /// Whether the map should participate.
    /// </param>
    /// <returns>
    /// Whether the profile declared the map.
    /// </returns>
    bool SetActionMapEnabled(
        string mapID,
        bool enabled
    );
}
