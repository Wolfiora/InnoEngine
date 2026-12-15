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
[EditorModule("settings-window", order = 20)]
public sealed class SettingsWindowModule : EditorModule, IEditorReloadGuard
{
    private EditorSettings m_editorSettings = null!;
    private ProjectSettingsEditor m_projectSettings = null!;
    private BuildPipeline m_buildPipeline = null!;
    private BuildSettingsEdits m_buildSettings = null!;
    private IEditorInteractionHost m_interactions = null!;
    private EditorReloadCoordinator m_reloads = null!;
    private const string PRESENTATION_FAILURE = "Settings presentation failed. Reload extensions or restart the Editor.";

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
        if (m_session is null || (m_session.editorCatalogRevision == m_editorSettings.catalogRevision
                                  && m_session.projectCatalogRevision == m_projectSettings.catalogRevision)
        ) {
            return;
        }
        m_session?.Dispose();
        m_session = new SettingsEditSession(
            m_editorSettings,
            m_projectSettings,
            m_buildPipeline,
            m_buildSettings,
            m_interactions
        );
        sessionRevision++;
    }

    /// <summary>
    /// Retires the editing session and prevents reopening until the catalog changes.
    /// </summary>
    public void FailPresentation()
    {
        m_failedCatalogRevision = m_editorSettings.catalogRevision;
        Close();
    }

    internal bool canOpen => m_failedCatalogRevision != m_editorSettings.catalogRevision;
    internal string? unavailableReason => canOpen ? null : PRESENTATION_FAILURE;

    /// <summary>
    /// Registers the admission boundary for generation-bound Settings editing.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        m_editorSettings = context.modules.Get<EditorSettings>();
        m_projectSettings = context.modules.Get<ProjectSettingsEditor>();
        m_buildPipeline = context.services.Get<BuildPipeline>();
        m_buildSettings = context.modules.Get<BuildSettingsEdits>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
        m_reloads = context.services.Get<EditorReloadCoordinator>();
        m_reloadGuard = m_reloads.RegisterGuard(this);
    }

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
            throw new InvalidOperationException(PRESENTATION_FAILURE);
        }
        if (!isVisible)
        {
            m_session = new SettingsEditSession(
                m_editorSettings,
                m_projectSettings,
                m_buildPipeline,
                m_buildSettings,
                m_interactions
            );
            sessionRevision++;
        }
        isVisible = true;
    }
}
