using System;
using System.Numerics;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Scene.Components;

using EngineVector3 = Inno.Core.Mathematics.Vector3;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.SceneView;

internal sealed partial class SceneViewPanel
{
    private bool HandleNavigation(
        EditorViewportNavigationProfile profile,
        bool hovered,
        Vector2 minimum,
        Vector2 maximum
    ) {
        EditorViewportNavigationState navigation = m_rendering.GetNavigationState(C_VIEWPORT_ID);
        if (!navigation.isInitialized || profile.capabilities == EditorViewportNavigationCapabilities.None)
        {
            m_navigationDrag = NavigationDrag.None;
            m_planarNavigation.Cancel();
            return false;
        }

        if (!profile.Supports(navigation.mode))
        {
            navigation.mode = profile.defaultMode;
        }
        EditorUIInput io = Gui.GetInput();
        if (m_navigationDrag != NavigationDrag.None && !Gui.IsMouseButtonDown(m_navigationDragButton))
        {
            m_navigationDrag = NavigationDrag.None;
        }

        bool panning = m_planarNavigation.Update(
            hovered && m_navigationDrag == NavigationDrag.None && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Pan),
            Gui.IsMouseClicked(ImGuiMouseButton.Left),
            Gui.IsMouseClicked(ImGuiMouseButton.Middle),
            Gui.IsMouseButtonDown(ImGuiMouseButton.Left),
            Gui.IsMouseButtonDown(ImGuiMouseButton.Middle),
            io.alt,
            allowAltPrimary: !profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Orbit)
        );
        if (hovered && !panning && m_navigationDrag == NavigationDrag.None)
        {
            if (io.alt && Gui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Orbit))
                {
                    m_navigationDrag = NavigationDrag.Orbit;
                    m_navigationDragButton = ImGuiMouseButton.Left;
                }
            }
            else if (Gui.IsMouseClicked(ImGuiMouseButton.Right) && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Fly))
            {
                m_navigationDrag = NavigationDrag.Fly;
                m_navigationDragButton = ImGuiMouseButton.Right;
            }
        }

        if (!io.wantsText && Gui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            m_planarNavigation.Cancel();
            m_navigationDrag = NavigationDrag.None;
            panning = false;
        }

        bool ownsPointer = panning || m_navigationDrag != NavigationDrag.None;
        if (!hovered && !ownsPointer)
        {
            return false;
        }
        float width = MathF.Max(1f, maximum.X - minimum.X);
        float height = MathF.Max(1f, maximum.Y - minimum.Y);
        float aspect = width / height;
        if (panning)
        {
            EditorViewportNavigation.Pan(navigation, new Vector2(io.mouseDelta.X, io.mouseDelta.Y), height);
            Gui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }

        switch (m_navigationDrag)
        {
            case NavigationDrag.Orbit:
                EditorViewportNavigation.Orbit(navigation, profile, new Vector2(io.mouseDelta.X, io.mouseDelta.Y));
                break;
            case NavigationDrag.Fly:
                var axes = new EngineVector3(
                    (Gui.IsKeyDown(ImGuiKey.D) ? 1f : 0f) - (Gui.IsKeyDown(ImGuiKey.A) ? 1f : 0f),
                    (Gui.IsKeyDown(ImGuiKey.E) ? 1f : 0f) - (Gui.IsKeyDown(ImGuiKey.Q) ? 1f : 0f),
                    (Gui.IsKeyDown(ImGuiKey.W) ? 1f : 0f) - (Gui.IsKeyDown(ImGuiKey.S) ? 1f : 0f)
                );
                EditorViewportNavigation.Fly(
                    navigation,
                    profile,
                    new Vector2(io.mouseDelta.X, io.mouseDelta.Y),
                    axes,
                    io.shift,
                    io.deltaTime
                );
                break;
        }

        if (hovered && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom) && io.wheel != 0f)
        {
            Vector2 pointer = (Gui.GetMousePos() - minimum) / new Vector2(width, height);
            EditorViewportNavigation.Zoom(navigation, profile, io.wheel, pointer, aspect);
        }
        if (hovered
            && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.FrameSelection)
            && Gui.IsKeyPressed(ImGuiKey.F, repeat: false)
        ) {
            EditorViewportFocusBounds? bounds = profile.focusBounds;
            if (bounds is null && TryGetSelectedTransform(out Transform? selected))
            {
                bounds = new EditorViewportFocusBounds(selected!.worldPosition, 0.5f);
            }
            if (bounds is EditorViewportFocusBounds focus)
            {
                EditorViewportNavigation.Frame(navigation, profile, focus);
            }
        }

        return ownsPointer;
    }

    private enum NavigationDrag
    {
        None,
        Orbit,
        Fly
    }
}
