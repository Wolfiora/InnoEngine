using System;
using System.Collections.Generic;
using Inno.Build;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

/// <summary>
/// Owns reversible project build-default edits independently of export execution and presentation.
/// </summary>
/// <remarks>
/// All calls run on the workspace owner thread. The host owns the borrowed store and History.
/// Capture before staging; submit the edited value through BuildSettingsActionIDs.APPLY.
/// </remarks>
[EditorModule("build-settings")]
public sealed class BuildSettingsEdits : EditorModule
{
    private readonly BuildSettingsHistory m_buildSettingsHistory = new();
    private readonly BuildSettingsStore m_settings;
    private readonly IEditorHistory m_history;

    internal BuildSettingsEdits(
        BuildSettingsStore settings,
        IEditorInteractionHost interactions
    ) {
        m_settings = settings;
        m_history = interactions.history;
    }

    /// <summary>
    /// Gets an isolated copy of the product-selected project defaults.
    /// </summary>
    public BuildSettings defaultSettings => m_settings.defaultSettings;

    /// <summary>
    /// Captures the current defaults and their expected document without changing settings or History.
    /// </summary>
    /// <returns>
    /// Caller-owned candidate and baseline; invalid documents throw without publishing an edit.
    /// </returns>
    public BuildSettingsEdit Capture()
        => new() { expectedDocument = m_settings.CaptureDocument(), value = m_settings.Load() };

    internal EditorActionResult Apply(BuildSettingsEdit edit)
    {
        byte[] before = m_settings.CaptureDocument();
        if (!before.AsSpan().SequenceEqual(edit.expectedDocument))
        {
            return new EditorActionResult(EditorActionStatus.Conflict, "Build settings changed after these values were staged.");
        }
        byte[] after = m_settings.CaptureDocument(edit.value);
        bool changed = !before.AsSpan().SequenceEqual(after);
        if (changed)
        {
            using EditorHistoryChange change = m_buildSettingsHistory.CreateChange(before, after);
            EditorHistoryResult applied = m_history.Execute("Apply Build Settings", change);
            if (!applied.succeeded)
            {
                return new EditorActionResult(applied);
            }
        }
        return new EditorActionResult(new Dictionary<string, string> { ["changed"] = changed ? "true" : "false" });
    }
}
