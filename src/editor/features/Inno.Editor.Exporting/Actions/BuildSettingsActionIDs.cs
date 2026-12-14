namespace Inno.Editor.Exporting;

/// <summary>
/// Identifies shared project build-default editing actions.
/// </summary>
public sealed class BuildSettingsActionIDs
{
    /// <summary>
    /// Applies a versioned BuildSettingsEdit through the project owner and shared History.
    /// </summary>
    public const string APPLY = "settings/apply-build";

    private BuildSettingsActionIDs() {}
}
