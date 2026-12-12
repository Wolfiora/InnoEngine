namespace Inno.Input;

/// <summary>
/// Records one ordered activation or deactivation of an action in the captured frame.
/// </summary>
/// <param name="actionID">
/// The stable action ID from the profile.
/// </param>
/// <param name="active">
/// Whether this edge activated the action.
/// </param>
public readonly record struct InputActionEdge(
    string actionID,
    bool active
);
