using System;
using Inno.Build;
using Inno.Editor.Core;
using Inno.Editor.Exporting;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Owns the staged settings session and its reload admission for the Editor window.
/// </summary>
/// <param name="editorSettings">
/// The Editor settings owner.
/// </param>
/// <param name="projectSettings">
/// The project settings owner.
/// </param>
/// <param name="buildPipeline">
/// The catalog of game targets and deployment modes.
/// </param>
/// <param name="buildSettings">
/// The build settings edit owner.
/// </param>
/// <param name="interactions">
/// The shared Editor interaction session.
/// </param>
/// <param name="reloads">
/// The extension reload coordinator.
/// </param>
[EditorModule("settings-window", order: 20)]
public sealed class SettingsWindowModule(
    EditorSettings editorSettings,
    ProjectSettingsEditor projectSettings,
    BuildPipeline buildPipeline,
    BuildSettingsEdits buildSettings,
    IEditorInteractionHost interactions,
    EditorReloadCoordinator reloads
) : EditorModule, IEditorReloadGuard
{
    private const string C_PRESENTATION_FAILURE = "Settings presentation failed. Reload extensions or restart the Editor.";

    private SettingsEditSession? m_session;
    private IDisposable? m_reloadGuard;
    private long m_failedCatalogRevision = long.MinValue;

    /// <summary>
    /// Gets whether the settings session is open.
    /// </summary>
    public bool isVisible { get; private set; }

    /// <summary>
    /// Gets the current staged editing session, or null when closed.
    /// </summary>
    public SettingsEditSession? session => m_session;

    /// <summary>
    /// Gets the revision of the owned settings session.
    /// </summary>
    public long sessionRevision { get; private set; }

    bool IEditorReloadGuard.canRequestReload => !isVisible;
    bool IEditorReloadGuard.canActivateReload => !isVisible;

    string? IEditorReloadGuard.blockingReason
        => isVisible ? "Close Settings before reloading scripts to retire its current-generation editing state." : null;

    /// <summary>
    /// Closes and retires the current editing session.
    /// </summary>
    public void Close()
    {
        m_session?.Dispose();
        isVisible = false;
        m_session = null;
        sessionRevision++;
    }

    /// <summary>
    /// Replaces the editing session when its settings catalogs change.
    /// </summary>
    public void RefreshIfCatalogChanged()
    {
        if (m_session is null || (m_session.editorCatalogRevision == editorSettings.catalogRevision
                                  && m_session.projectCatalogRevision == projectSettings.catalogRevision)
        ) {
            return;
        }
        m_session?.Dispose();
        m_session = new SettingsEditSession(
            editorSettings,
            projectSettings,
            buildPipeline,
            buildSettings,
            interactions
        );
        sessionRevision++;
    }

    /// <summary>
    /// Retires the editing session and prevents reopening until the catalog changes.
    /// </summary>
    public void FailPresentation()
    {
        m_failedCatalogRevision = editorSettings.catalogRevision;
        Close();
    }

    internal bool canOpen => m_failedCatalogRevision != editorSettings.catalogRevision;
    internal string? unavailableReason => canOpen ? null : C_PRESENTATION_FAILURE;

    /// <summary>
    /// Registers the admission boundary for generation-bound Settings editing.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context) => m_reloadGuard = reloads.RegisterGuard(this);

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        Close();
        m_reloadGuard?.Dispose();
        m_reloadGuard = null;
    }

    internal void Open()
    {
        if (!canOpen)
        {
            throw new InvalidOperationException(C_PRESENTATION_FAILURE);
        }
        if (!isVisible)
        {
            m_session = new SettingsEditSession(
                editorSettings,
                projectSettings,
                buildPipeline,
                buildSettings,
                interactions
            );
            sessionRevision++;
        }
        isVisible = true;
    }
}
