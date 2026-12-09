using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Identifies a field in the staged Settings form.
/// </summary>
public sealed class SettingsField
{
    private readonly BuildSettingsField? m_build;
    private readonly EditorSetting? m_editor;
    private readonly ProjectSettingEditor? m_project;

    internal SettingsField(EditorSetting definition)
    {
        m_editor = definition;
        this.scope = SettingsScope.Editor;
        this.path = definition.path;
        this.pagePath = definition.pagePath;
        this.label = definition.label;
        this.order = definition.order;
        this.section = definition.section ?? string.Empty;
        this.description = definition.description;
    }

    internal SettingsField(ProjectSettingEditor definition)
    {
        m_project = definition;
        this.scope = SettingsScope.Project;
        this.path = definition.path;
        this.pagePath = definition.pagePath;
        this.label = definition.label;
        this.order = definition.order;
        this.section = definition.section ?? string.Empty;
        this.description = definition.description;
    }

    internal SettingsField(BuildSettingsField definition)
    {
        m_build = definition;
        this.scope = SettingsScope.Build;
        this.path = definition.path;
        this.pagePath = definition.pagePath;
        this.label = definition.label;
        this.order = 0;
        this.section = definition.section;
        this.description = definition.description;
    }

    /// <summary>
    /// Gets the full field path.
    /// </summary>
    public string path { get; }

    /// <summary>
    /// Gets the field label.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets the group within the page.
    /// </summary>
    public string section { get; }

    /// <summary>
    /// Gets the explanation shown with the field.
    /// </summary>
    public string description { get; }

    /// <summary>
    /// Gets the Editor definition when the field belongs to Editor Settings.
    /// </summary>
    public EditorSetting? editor => m_editor;

    /// <summary>
    /// Gets the Project definition when the field belongs to Project Settings.
    /// </summary>
    public ProjectSettingEditor? project => m_project;

    /// <summary>
    /// Gets the Build Settings key when the field belongs to Build Settings.
    /// </summary>
    public BuildSettingsKey? buildKey => m_build?.key;

    internal SettingsScope scope { get; }

    internal string pagePath { get; }

    internal int order { get; }

    internal BuildSettingsField? build => m_build;
}
