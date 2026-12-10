using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Inno.Core.Logging;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private const string SCENE_MODE_SETTINGS = "SceneModes";
    private const string PROJECT_DEFAULT_MODE = "defaultMode";
    private readonly List<WeakReference<EditorSceneViewportSession>> m_sceneViewports = [];
    private string? m_missingProjectMode;

    IReadOnlyList<EditorSceneModeAttribute> IEditorInteractionHost.GetSceneModes()
        => m_catalog?.extensions.sceneModes.Select(static entry => entry.metadata).ToArray() ?? [];

    string? IEditorInteractionHost.UpdateSceneMode(
        EditorSceneViewportSession viewport,
        Guid? activeSceneID,
        Func<Type, bool> containsComponent
    ) {
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentNullException.ThrowIfNull(containsComponent);
        if (!viewport.IsOwnedBy(this))
        {
            return null;
        }
        if (viewport.hasMode && viewport.activeSceneID == activeSceneID)
        {
            return viewport.registeredModeID;
        }

        (EditorSceneModeAttribute metadata, IEditorSceneMode mode)[] modes = m_catalog?.extensions.sceneModes ?? [];
        _ = m_editor.layout.TryGetSection(SCENE_MODE_SETTINGS, out IReadOnlyDictionary<string, string> settings);
        string? requested = null;
        if (activeSceneID is { } sceneID)
        {
            requested = settings.GetValueOrDefault(SceneModeKey(viewport.viewportID, sceneID));
        }
        string? configured = settings.GetValueOrDefault(PROJECT_DEFAULT_MODE);
        bool hasProjectDefault = !string.IsNullOrWhiteSpace(configured) && modes.Any(entry => entry.metadata.id == configured);
        string? missing = !hasProjectDefault && !string.IsNullOrWhiteSpace(configured) ? configured : null;
        if (missing is not null && missing != m_missingProjectMode && modes.Length > 0)
        {
            m_log.Write(LogLevel.Warn, "Configured Scene mode '{0}' is not available.", [missing]);
            m_missingProjectMode = missing;
        }
        else if (missing is null)
        {
            m_missingProjectMode = null;
        }

        string? selected = modes.FirstOrDefault(entry => entry.metadata.id == requested).metadata?.id
                           ?? (activeSceneID.HasValue ? FindSceneAffinity(modes, containsComponent) : null)
                           ?? (hasProjectDefault ? configured : null)
                           ?? modes.FirstOrDefault().metadata?.id;
        viewport.activeSceneID = activeSceneID;
        if (selected is not null)
        {
            _ = OpenSceneMode(viewport, selected);
        }
        return selected;
    }

    bool IEditorInteractionHost.SelectSceneMode(
        EditorSceneViewportSession viewport,
        string modeID
    ) {
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentException.ThrowIfNullOrWhiteSpace(modeID);
        if (!viewport.IsOwnedBy(this))
        {
            return false;
        }
        if (viewport.registeredModeID != modeID && !OpenSceneMode(viewport, modeID))
        {
            return false;
        }
        if (viewport.activeSceneID is { } sceneID)
        {
            _ = m_editor.layout.TryGetSection(SCENE_MODE_SETTINGS, out IReadOnlyDictionary<string, string> existing);
            var settings = new Dictionary<string, string>(existing, StringComparer.Ordinal)
            {
                [SceneModeKey(viewport.viewportID, sceneID)] = modeID
            };
            m_editor.layout.SetSection(SCENE_MODE_SETTINGS, settings);
        }
        return true;
    }

    IReadOnlyList<EditorSceneToolAttribute> IEditorInteractionHost.GetSceneTools(string modeID)
        => m_catalog?.extensions.sceneTools
            .Where(entry => entry.metadata.modeID == modeID)
            .Select(static entry => entry.metadata)
            .ToArray() ?? [];

    bool IEditorInteractionHost.OpenSceneMode(
        EditorSceneViewportSession viewport,
        string modeID
    ) => OpenSceneMode(viewport, modeID);

    bool IEditorInteractionHost.OpenSceneTool(
        EditorSceneViewportSession viewport,
        string? toolID
    ) {
        ArgumentNullException.ThrowIfNull(viewport);
        if (!viewport.IsOwnedBy(this) || viewport.registeredModeID is not { } modeID)
        {
            return false;
        }
        IEditorSceneTool? tool = toolID is null
                                 ? null
                                 : m_catalog?.extensions.sceneTools
                                     .FirstOrDefault(entry => entry.metadata.id == toolID && entry.metadata.modeID == modeID).tool;
        if (toolID is not null && tool is null)
        {
            return false;
        }
        viewport.SetTool(tool);
        return true;
    }

    internal void RetireSceneViewports()
    {
        foreach (WeakReference<EditorSceneViewportSession> reference in m_sceneViewports.ToArray())
        {
            if (reference.TryGetTarget(out EditorSceneViewportSession? viewport) && viewport.IsOwnedBy(this))
            {
                viewport.SetMode(null, EditorSceneCancelReason.ExtensionsReloaded);
            }
        }
        m_sceneViewports.Clear();
    }

    private bool OpenSceneMode(
        EditorSceneViewportSession viewport,
        string modeID
    ) {
        ArgumentNullException.ThrowIfNull(viewport);
        ArgumentException.ThrowIfNullOrWhiteSpace(modeID);
        if (!viewport.IsOwnedBy(this))
        {
            return false;
        }
        IEditorSceneMode? mode = m_catalog?.extensions.sceneModes
            .FirstOrDefault(entry => entry.metadata.id == modeID).mode;
        if (mode is null)
        {
            return false;
        }

        viewport.SetMode(mode);
        viewport.registeredModeID = modeID;
        m_sceneViewports.RemoveAll(reference => (
            !reference.TryGetTarget(out EditorSceneViewportSession? active)
            || !active.IsOwnedBy(this) || ReferenceEquals(active, viewport)
        ));
        m_sceneViewports.Add(new WeakReference<EditorSceneViewportSession>(viewport));
        return true;
    }

    private string? FindSceneAffinity(
        (EditorSceneModeAttribute metadata, IEditorSceneMode mode)[] modes,
        Func<Type, bool> containsComponent
    ) {
        int bestScore = 0;
        string? bestMode = null;
        foreach ((EditorSceneModeAttribute metadata, IEditorSceneMode mode) in modes)
        {
            if (mode is not IEditorSceneModeAffinity affinity)
            {
                continue;
            }
            var context = new EditorSceneModeAffinityContext(containsComponent);
            try
            {
                int score = affinity.Rate(context);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMode = metadata.id;
                }
            }
            catch (Exception failure)
            {
                m_log.Write(LogLevel.Error, "Scene mode '{0}' affinity failed: {1}", [metadata.id, failure]);
            }
            finally
            {
                context.End();
            }
        }
        return bestMode;
    }

    private static string SceneModeKey(
        string viewportID,
        Guid sceneID
    ) => $"{Convert.ToHexString(Encoding.UTF8.GetBytes(viewportID))}.{sceneID:N}";
}
