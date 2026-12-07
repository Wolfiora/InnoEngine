using System.Collections.Generic;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Describes one page in the staged settings form.
/// </summary>
/// <param name="path">
/// The full page path.
/// </param>
/// <param name="label">
/// The page title.
/// </param>
/// <param name="description">
/// The explanation accompanying the page.
/// </param>
/// <param name="settings">
/// Fields defined directly on the page.
/// </param>
/// <param name="children">
/// Pages grouped below this page.
/// </param>
public sealed record SettingsPage(
    string path,
    string label,
    string description,
    IReadOnlyList<SettingsField> settings,
    IReadOnlyList<SettingsPage> children
) {
    /// <summary>
    /// Gets whether this page owns any fields directly.
    /// </summary>
    public bool hasSettings => settings.Count > 0;
}
