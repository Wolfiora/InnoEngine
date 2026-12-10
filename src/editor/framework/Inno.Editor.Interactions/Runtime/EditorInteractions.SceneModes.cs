using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private readonly List<WeakReference<EditorSceneViewportSession>> m_sceneViewports = [];

    IReadOnlyList<EditorSceneModeAttribute> IEditorInteractionHost.GetSceneModes()
        => m_catalog?.extensions.sceneModes.Select(static entry => entry.metadata).ToArray() ?? [];

    IReadOnlyList<EditorSceneToolAttribute> IEditorInteractionHost.GetSceneTools(string modeID)
        => m_catalog?.extensions.sceneTools
            .Where(entry => entry.metadata.modeID == modeID)
            .Select(static entry => entry.metadata)
            .ToArray() ?? [];

    bool IEditorInteractionHost.OpenSceneMode(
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
}
