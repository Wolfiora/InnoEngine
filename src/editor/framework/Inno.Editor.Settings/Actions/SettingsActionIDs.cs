namespace Inno.Editor.Settings;

/// <summary>
/// Identifies settings operations shared by authoring clients and presentation.
/// </summary>
public sealed class SettingsActionIDs
{
    /// <summary>
    /// Applies a ProjectSettingsEdit using the owning project's reference context and shared History.
    /// </summary>
    public const string APPLY_PROJECT = "settings/apply-project";

    /// <summary>
    /// Applies an EditorSettingsEdit in one reversible owner operation; changed reports whether values were persisted.
    /// </summary>
    public const string APPLY_EDITOR = "settings/apply-editor";

    private SettingsActionIDs() {}
}
