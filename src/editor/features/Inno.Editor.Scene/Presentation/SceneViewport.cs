using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.References;

namespace Inno.Editor.Scene;

/// <summary>
/// Coordinates scene-specific cameras, contributor tools and interaction ownership independently of the window system.
/// </summary>
public sealed class SceneViewport : IDisposable
{
    private readonly string m_viewportID;
    private readonly IEditorInteractionHost m_host;
    private readonly Dictionary<Guid, View> m_views = [];
    private readonly EditorSceneViewportSession m_session;
    private readonly SceneOverlayProjection m_projection = new();
    private View? m_current;
    private string? m_registered;
    private SceneDocumentTool? m_tool;
    private EditorDocumentView? m_frame;
    private ulong m_selection;
    private Guid? m_sceneID;

    /// <summary>
    /// Creates a controller for a single presentation surface.
    /// </summary>
    /// <param name="viewportID">
    /// Stable identity of the viewport.
    /// </param>
    /// <param name="host">
    /// Interaction and document owner.
    /// </param>
    public SceneViewport(
        string viewportID,
        IEditorInteractionHost host
    ) {
        m_viewportID = viewportID;
        m_host = host;
        m_session = new EditorSceneViewportSession(viewportID, host);
    }

    /// <summary>
    /// Gets the input session owned by this viewport.
    /// </summary>
    public EditorSceneViewportSession session => m_session;

    /// <summary>
    /// Gets the active mode identity.
    /// </summary>
    public string? modeID => m_registered ?? m_frame?.modeID ?? m_current?.mode;

    /// <summary>
    /// Gets the active tool identity.
    /// </summary>
    public string? toolID => m_current?.tool;

    /// <summary>
    /// Gets the current mode choices.
    /// </summary>
    public IReadOnlyList<(string id, string label)> modes { get; private set; } = [];

    /// <summary>
    /// Gets the controls available to the current selection.
    /// </summary>
    public IReadOnlyList<(string id, string label)> tools { get; private set; } = [];

    /// <summary>
    /// Gets the latest rejected interaction, if any.
    /// </summary>
    public string? error => m_tool?.error;

    /// <summary>
    /// Gets the projected overlay used for drawing and picking.
    /// </summary>
    public SceneOverlayProjection projection => m_projection;

    /// <summary>
    /// Activates the current scene and retires all closed scene state before handling new input.
    /// </summary>
    /// <param name="scenes">
    /// Active document source.
    /// </param>
    /// <param name="content">
    /// Borrowed scope containing the scenes visible in this viewport.
    /// </param>
    public void Update(
        IEditorGameScenePresentation scenes,
        ContentReadScope content
    ) {
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(content);
        if (!m_host.TryGetModule(out EditorRenderingModule? rendering) || rendering is null
            || !m_host.TryGetModule(out SceneQueries? queries) || queries is null
        ) {
            return;
        }

        if (m_current is null || m_sceneID != content.activeContent || !m_session.hasMode)
        {
            m_session.SetMode(null);
            m_projection.Clear();
            m_sceneID = content.activeContent;
            Guid key = m_sceneID.GetValueOrDefault();
            if (!m_views.TryGetValue(key, out m_current))
            {
                m_views.Add(key, m_current = new View());
            }
            m_registered = m_host.UpdateSceneMode(
                m_session,
                m_sceneID,
                type => scenes.ContainsActiveSceneComponent(content, type)
            );
            if (m_registered is null || m_current.mode is not null)
            {
                OpenContributor(rendering, queries);
            }
            else
            {
                rendering.BindSceneView(m_viewportID, null, m_current.camera);
                _ = m_host.OpenSceneTool(m_session, m_current.tool);
            }
        }
        if (m_views.Count > 1)
        {
            foreach (Guid id in m_views.Keys
                .Where(id => id != m_sceneID && !content.contents.Any(item => item.persistentID == id))
                .ToArray()
            ) {
                m_views.Remove(id);
            }
        }
        m_current.camera = rendering.GetNavigationState(m_viewportID);
        EditorDocumentView? frame = rendering.GetDocumentView(m_viewportID);
        if (m_selection != m_host.selection.version || m_frame != frame)
        {
            // Camera input belongs to the mode. Only document tools depend on a particular frame.
            bool modeChanged = frame is not null && frame.modeID != m_current.mode;
            bool toolLostFrame = frame is null && m_tool?.hasInteraction == true;
            if (m_selection != m_host.selection.version || modeChanged || toolLostFrame)
            {
                m_session.Cancel(EditorSceneCancelReason.PreviewRetired);
            }
            m_selection = m_host.selection.version;
            m_frame = frame;
        }
        if (m_registered is null && frame?.modeID is { } actual)
        {
            m_current.mode = actual;
        }
        RefreshChoices();
    }

    /// <summary>
    /// Selects a mode for the active scene and cancels any unfinished gesture.
    /// </summary>
    /// <param name="id">
    /// Identifier from the current mode choices.
    /// </param>
    public void SelectMode(string id)
    {
        if (m_current is null || id == modeID || !m_host.TryGetModule(out EditorRenderingModule? rendering) || rendering is null
            || !m_host.TryGetModule(out SceneQueries? queries) || queries is null
        ) {
            return;
        }
        if (m_frame?.modes.ContainsKey(id) == true)
        {
            m_current.mode = id;
            m_current.camera = new EditorViewportNavigationState();
            m_current.tool = null;
            OpenContributor(rendering, queries);
        }
        else if (m_host.SelectSceneMode(m_session, id))
        {
            m_registered = id;
            m_current.mode = null;
            m_current.camera = new EditorViewportNavigationState();
            m_current.tool = null;
            m_tool = null;
            rendering.BindSceneView(m_viewportID, null, m_current.camera);
        }
        m_frame = null;
        m_projection.Clear();
        RefreshChoices();
    }

    /// <summary>
    /// Selects a compatible tool or returns to ordinary picking.
    /// </summary>
    /// <param name="id">
    /// Tool identifier or null to clear the active tool.
    /// </param>
    public void SelectTool(string? id)
    {
        if (m_current is null || id == m_current.tool || id is not null && !tools.Any(item => item.id == id))
        {
            return;
        }
        if (m_registered is not null && !m_host.OpenSceneTool(m_session, id))
        {
            return;
        }
        if (m_registered is null)
        {
            m_session.Cancel(EditorSceneCancelReason.ToolChanged);
        }
        m_current.tool = id;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_session.Dispose();
        m_projection.Clear();
        m_views.Clear();
        m_current = null;
        m_frame = null;
        m_tool = null;
    }

    internal Guid? sceneID => m_sceneID;
    internal EditorDocumentView? frame => m_frame;
    internal IEditorInteractionHost host => m_host;

    private void OpenContributor(
        EditorRenderingModule rendering,
        SceneQueries queries
    ) {
        m_registered = null;
        m_session.SetMode(new ContributorNavigation(rendering, queries));
        m_tool = new SceneDocumentTool(this, queries);
        m_session.SetTool(m_tool);
        rendering.BindSceneView(m_viewportID, m_current!.mode, m_current.camera);
    }

    private void RefreshChoices()
    {
        modes = [.. m_host.GetSceneModes().Select(static entry => (entry.id, entry.label))];
        if (m_frame is not null)
        {
            modes = [.. modes, .. m_frame.modes.Select(static pair => (pair.Key, pair.Value))];
        }
        if (m_registered is not null)
        {
            tools = [.. m_host.GetSceneTools(m_registered).Select(static entry => (entry.id, entry.label))];
            return;
        }
        tools = m_frame?.selected == (m_host.selection.selectedTarget as IdentityObject)?.identity.persistentID
                && m_frame is not null
                ? [.. m_frame.tools.DistinctBy(static item => item.id, StringComparer.Ordinal).Select(static item => (item.id, item.label))]
                : [];
    }

    private sealed class View
    {
        internal string? mode { get; set; }
        internal string? tool { get; set; }
        internal EditorViewportNavigationState camera { get; set; } = new();
    }
}
