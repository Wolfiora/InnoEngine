using System;
using System.Numerics;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Scene.Components;

using EngineQuaternion = Inno.Core.Mathematics.Quaternion;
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

        if (!SupportsMode(profile, navigation.mode))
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
            Pan(navigation, new Vector2(io.mouseDelta.X, io.mouseDelta.Y), height);
            Gui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }

        switch (m_navigationDrag)
        {
            case NavigationDrag.Orbit:
                Orbit(navigation, profile, new Vector2(io.mouseDelta.X, io.mouseDelta.Y));
                break;
            case NavigationDrag.Fly:
                Fly(navigation, profile, io);
                break;
        }

        if (hovered && profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Zoom) && io.wheel != 0f)
        {
            Zoom(navigation, profile, io.wheel, minimum, width, height, aspect);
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
                Frame(navigation, profile, focus);
            }
        }

        return ownsPointer;
    }

    private static void Pan(
        EditorViewportNavigationState navigation,
        Vector2 mouseDelta,
        float height
    ) {
        float verticalSpan = navigation.projection == EditorViewportProjection.Orthographic
                             ? navigation.orthographicSize * 2f
                             : 2f * navigation.focusDistance * MathF.Tan(navigation.fieldOfView * MathF.PI / 360f);
        float unitsPerPixel = verticalSpan / height;
        EngineVector3 right = EngineVector3.Transform(EngineVector3.RIGHT, navigation.rotation);
        EngineVector3 up = EngineVector3.Transform(EngineVector3.UP, navigation.rotation);
        EngineVector3 delta = right * (-mouseDelta.X * unitsPerPixel) + up * (mouseDelta.Y * unitsPerPixel);
        navigation.position += delta;
        navigation.pivot += delta;
    }

    private static void Orbit(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        Vector2 mouseDelta
    ) {
        EngineVector3 worldUp = GetWorldUp(profile);
        float sensitivity = GetPositive(profile.rotationSensitivity, 0.005f);
        EngineQuaternion yaw = EngineQuaternion.CreateFromAxisAngle(worldUp, -mouseDelta.X * sensitivity);
        EngineQuaternion yawed = (yaw * navigation.rotation).normalized;
        EngineVector3 right = EngineVector3.Transform(EngineVector3.RIGHT, yawed).normalized;
        navigation.rotation = ApplyConstrainedPitch(yawed, right, worldUp, -mouseDelta.Y * sensitivity);
        navigation.mode = EditorViewportNavigationMode.Orbit;
        EngineVector3 forward = EngineVector3.Transform(EngineVector3.FORWARD, navigation.rotation);
        navigation.position = navigation.pivot - forward * navigation.focusDistance;
    }

    private static void Fly(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        EditorUIInput io
    ) {
        float sensitivity = GetPositive(profile.rotationSensitivity, 0.005f);
        EngineVector3 worldUp = GetWorldUp(profile);
        EngineQuaternion yaw = EngineQuaternion.CreateFromAxisAngle(worldUp, -io.mouseDelta.X * sensitivity);
        EngineQuaternion yawed = (yaw * navigation.rotation).normalized;
        EngineVector3 right = EngineVector3.Transform(EngineVector3.RIGHT, yawed).normalized;
        navigation.rotation = ApplyConstrainedPitch(yawed, right, worldUp, -io.mouseDelta.Y * sensitivity);
        navigation.mode = EditorViewportNavigationMode.Fly;
        EngineVector3 movement = EngineVector3.ZERO;
        EngineVector3 forward = EngineVector3.Transform(EngineVector3.FORWARD, navigation.rotation);
        right = EngineVector3.Transform(EngineVector3.RIGHT, navigation.rotation);
        if (Gui.IsKeyDown(ImGuiKey.W))
        {
            movement += forward;
        }
        if (Gui.IsKeyDown(ImGuiKey.S))
        {
            movement -= forward;
        }
        if (Gui.IsKeyDown(ImGuiKey.D))
        {
            movement += right;
        }
        if (Gui.IsKeyDown(ImGuiKey.A))
        {
            movement -= right;
        }
        if (Gui.IsKeyDown(ImGuiKey.E))
        {
            movement += worldUp;
        }
        if (Gui.IsKeyDown(ImGuiKey.Q))
        {
            movement -= worldUp;
        }
        if (movement.LengthSquared() > 0.000001f)
        {
            float multiplier = io.shift ? GetPositive(profile.fastMovementMultiplier, 4f) : 1f;
            navigation.position += movement.normalized * navigation.movementSpeed * multiplier * MathF.Max(0f, io.deltaTime);
            navigation.pivot = navigation.position + forward * navigation.focusDistance;
        }
    }

    private static void Zoom(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        float wheel,
        Vector2 minimum,
        float width,
        float height,
        float aspect
    ) {
        float zoomSensitivity = GetPositive(profile.zoomSensitivity, 0.16f);
        if (navigation.projection == EditorViewportProjection.Orthographic)
        {
            Vector2 mouse = Gui.GetMousePos();
            float normalizedX = Math.Clamp((mouse.X - minimum.X) / width, 0f, 1f);
            float normalizedY = Math.Clamp((mouse.Y - minimum.Y) / height, 0f, 1f);
            float previousSize = navigation.orthographicSize;
            EngineVector3 previousOffset = GetViewportOffset(normalizedX, normalizedY, previousSize, aspect, navigation.rotation);
            float minimumSize = GetPositive(profile.minimumOrthographicSize, 0.001f);
            float maximumSize = MathF.Max(minimumSize, GetPositive(profile.maximumOrthographicSize, 100000f));
            float nextSize = Math.Clamp(
                previousSize / EditorPlanarNavigation.WheelFactor(wheel, zoomSensitivity),
                minimumSize,
                maximumSize
            );
            EngineVector3 nextOffset = GetViewportOffset(normalizedX, normalizedY, nextSize, aspect, navigation.rotation);
            EngineVector3 delta = previousOffset - nextOffset;
            navigation.position += delta;
            navigation.pivot += delta;
            navigation.orthographicSize = nextSize;
            return;
        }

        float minimumDistance = GetPositive(profile.minimumFocusDistance, 0.01f);
        float maximumDistance = MathF.Max(minimumDistance, GetPositive(profile.maximumFocusDistance, 1000000f));
        navigation.focusDistance = Math.Clamp(
            navigation.focusDistance / EditorPlanarNavigation.WheelFactor(wheel, zoomSensitivity),
            minimumDistance,
            maximumDistance
        );
        EngineVector3 direction = EngineVector3.Transform(EngineVector3.FORWARD, navigation.rotation);
        navigation.position = navigation.pivot - direction * navigation.focusDistance;
    }

    private static void Frame(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        EditorViewportFocusBounds focus
    ) {
        float padding = GetPositive(profile.framePadding, 1.25f);
        float radius = MathF.Max(focus.radius, 0.01f);
        navigation.pivot = focus.center;
        EngineVector3 forward = EngineVector3.Transform(EngineVector3.FORWARD, navigation.rotation);
        if (navigation.projection == EditorViewportProjection.Orthographic)
        {
            float minimumSize = GetPositive(profile.minimumOrthographicSize, 0.001f);
            float maximumSize = MathF.Max(minimumSize, GetPositive(profile.maximumOrthographicSize, 100000f));
            navigation.orthographicSize = Math.Clamp(radius * padding, minimumSize, maximumSize);
            navigation.focusDistance = MathF.Max(navigation.focusDistance, radius * 2f);
        }
        else
        {
            float halfFov = navigation.fieldOfView * MathF.PI / 360f;
            float distance = radius * padding / MathF.Max(0.001f, MathF.Tan(halfFov));
            navigation.focusDistance = Math.Clamp(
                distance,
                GetPositive(profile.minimumFocusDistance, 0.01f),
                GetPositive(profile.maximumFocusDistance, 1000000f)
            );
        }

        navigation.position = focus.center - forward * navigation.focusDistance;
    }

    private static bool SupportsMode(
        EditorViewportNavigationProfile profile,
        EditorViewportNavigationMode mode
    ) => mode switch
    {
        EditorViewportNavigationMode.Orbit => profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Orbit),
        EditorViewportNavigationMode.Fly => profile.capabilities.HasFlag(EditorViewportNavigationCapabilities.Fly),
        _ => (profile.capabilities & EditorViewportNavigationCapabilities.Planar) != 0
    };

    private static EngineQuaternion ApplyConstrainedPitch(
        EngineQuaternion yawed,
        EngineVector3 right,
        EngineVector3 worldUp,
        float angle
    ) {
        EngineQuaternion pitch = EngineQuaternion.CreateFromAxisAngle(right, angle);
        EngineQuaternion candidate = (pitch * yawed).normalized;
        EngineVector3 forward = EngineVector3.Transform(EngineVector3.FORWARD, candidate).normalized;
        return MathF.Abs(EngineVector3.Dot(forward, worldUp)) < 0.999f ? candidate : yawed;
    }

    private static EngineVector3 GetWorldUp(EditorViewportNavigationProfile profile)
        => profile.worldUp.LengthSquared() > 0.000001f ? profile.worldUp.normalized : EngineVector3.UP;

    private static float GetPositive(
        float value,
        float fallback
    ) => float.IsFinite(value) && value > 0f ? value : fallback;

    private static EngineVector3 GetViewportOffset(
        float normalizedX,
        float normalizedY,
        float halfHeight,
        float aspect,
        EngineQuaternion rotation
    ) {
        var local = new EngineVector3((normalizedX * 2f - 1f) * halfHeight * aspect, (1f - normalizedY * 2f) * halfHeight, 0f);
        return EngineVector3.Transform(local, rotation);
    }

    private enum NavigationDrag
    {
        None,
        Orbit,
        Fly
    }
}
