using System;
using System.Collections.Generic;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Inspector;

[PropertyDrawer(typeof(GameObject), useForChildren: true, priority: 100)]
[PropertyDrawer(typeof(GameComponent), useForChildren: true, priority: 100)]
internal sealed class EngineObjectReferencePropertyDrawer : IPropertyDrawer
{
    private const nuint C_SEARCH_BUFFER_SIZE = 256;
    private readonly Dictionary<string, string> m_searchByPath = new(StringComparer.Ordinal);
    private readonly RuntimeSession m_runtimeSession;

    internal EngineObjectReferencePropertyDrawer(RuntimeSession runtimeSession)
    {
        ArgumentNullException.ThrowIfNull(runtimeSession);
        m_runtimeSession = runtimeSession;
    }

    /// <summary>
    /// Renders the value presentation for the current editor frame.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void Draw(PropertyDrawContext context)
    {
        Type targetType = context.propertyType;
        EngineObject? selected = context.GetValue() as EngineObject;
        List<EngineObject> candidates = CollectCandidates(targetType);
        string preview = selected is null || selected.isDestroyed ? "None" : GetDisplayName(selected);
        bool open = EditorUI.current.widgets.BeginBoundedCombo($"##{context.path}", preview);
        _ = EditorDragDropRenderer.Target(
            context.interactions.For(
                InspectorInteractionIDs.C_ENGINE_OBJECT_REFERENCE_AREA,
                new EngineObjectReferenceDropTarget(targetType, value => context.SetValue(value))
            )
        );
        if (!open)
        {
            return;
        }
        try
        {
            string search = m_searchByPath.TryGetValue(context.path, out string? currentSearch) ? currentSearch : string.Empty;
            _ = EditorUI.current.widgets.SearchInput(context.path, "Search scene objects...", ref search, C_SEARCH_BUFFER_SIZE);
            m_searchByPath[context.path] = search;
            if (Gui.Selectable("None", selected is null))
            {
                context.SetValue(null);
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                EngineObject candidate = candidates[i];
                string displayName = GetDisplayName(candidate);
                if (!string.IsNullOrWhiteSpace(search) && displayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (Gui.Selectable(displayName, ReferenceEquals(candidate, selected)))
                {
                    context.SetValue(candidate);
                }
            }
        }
        finally
        {
            EditorUI.current.widgets.EndBoundedCombo();
        }
    }

    private List<EngineObject> CollectCandidates(Type targetType)
    {
        GameScene? activeScene = m_runtimeSession.scenes.activeScene;
        IReadOnlyList<GameObject> objects = activeScene?.GetObjects() ?? [];
        var candidates = new List<EngineObject>(objects.Count);
        for (int objectIndex = 0; objectIndex < objects.Count; objectIndex++)
        {
            GameObject gameObject = objects[objectIndex];
            if (targetType.IsInstanceOfType(gameObject))
            {
                candidates.Add(gameObject);
            }
            IReadOnlyList<GameComponent> components = gameObject.GetComponents();
            for (int componentIndex = 0; componentIndex < components.Count; componentIndex++)
            {
                if (targetType.IsInstanceOfType(components[componentIndex]))
                {
                    candidates.Add(components[componentIndex]);
                }
            }
        }

        return candidates;
    }

    private static string GetDisplayName(EngineObject target)
        => target switch
    {
        GameObject gameObject => gameObject.name,
        GameComponent component => $"{component.gameObject.name} ({component.GetType().Name})",
        _ => target.GetType().Name
    };
}
