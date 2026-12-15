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
    private BuildSettingsStore m_settings = default!;
    private IEditorHistory m_history = default!;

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
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Build settings changed after these values were staged.");
        }
        byte[] after = m_settings.CaptureDocument(edit.value);
        bool changed = !before.AsSpan().SequenceEqual(after);
        if (changed)
        {
            using EditorHistoryChange change = BuildSettingsHistory.CreateChange(before, after);
            EditorHistoryResult applied = m_history.Execute("Apply Build Settings", change);
            if (!applied.succeeded)
            {
                return EditorActionResult.FromHistory(applied);
            }
        }
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["changed"] = changed ? "true" : "false" });
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        BuildSettingsStore settings = context.services.Get<BuildSettingsStore>();
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        m_settings = settings;
        m_history = interactions.history;
    }
}
