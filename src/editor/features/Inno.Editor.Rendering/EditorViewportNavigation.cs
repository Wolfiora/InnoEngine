using System;
using System.Numerics;
using Inno.Editor.Interactions;

using EngineQuaternion = Inno.Core.Mathematics.Quaternion;
using EngineVector3 = Inno.Core.Mathematics.Vector3;

namespace Inno.Editor.Rendering;

/// <summary>
/// Applies presentation-independent camera operations to a viewport's navigation state.
/// </summary>
public sealed class EditorViewportNavigation
{
    private readonly EditorPlanarNavigation m_editorPlanarNavigation = new();

    /// <summary>
    /// Translates the camera and its orbit pivot along the image plane.
    /// </summary>
    /// <param name="navigation">
    /// The viewport's current camera state.
    /// </param>
    /// <param name="mouseDelta">
    /// The logical-pixel pointer delta.
    /// </param>
    /// <param name="height">
    /// The viewport's positive logical height.
    /// </param>
    public void Pan(
        EditorViewportNavigationState navigation,
        Vector2 mouseDelta,
        float height
    ) {
        float verticalSpan = navigation.projection == EditorViewportProjection.Orthographic
                             ? navigation.orthographicSize * 2f
                             : 2f * navigation.focusDistance * MathF.Tan(navigation.fieldOfView * MathF.PI / 360f);
        float unitsPerPixel = verticalSpan / height;
        EngineVector3 right = new EngineVector3(1, 0, 0).Transform(navigation.rotation);
        EngineVector3 up = new EngineVector3(0, 1, 0).Transform(navigation.rotation);
        EngineVector3 delta = right * (-mouseDelta.X * unitsPerPixel) + up * (mouseDelta.Y * unitsPerPixel);
        navigation.position += delta;
        navigation.pivot += delta;
    }

    /// <summary>
    /// Rotates around the current camera pivot.
    /// </summary>
    /// <param name="navigation">
    /// The viewport's current camera state.
    /// </param>
    /// <param name="profile">
    /// The active contributor's navigation profile.
    /// </param>
    /// <param name="mouseDelta">
    /// The logical-pixel pointer delta.
    /// </param>
    public void Orbit(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        Vector2 mouseDelta
    ) {
        var rotations = new Inno.Core.Mathematics.RotationFactory();
        EngineVector3 worldUp = GetWorldUp(profile);
        float sensitivity = GetPositive(profile.rotationSensitivity, 0.005f);
        EngineQuaternion yaw = rotations.CreateFromAxisAngle(worldUp, -mouseDelta.X * sensitivity);
        EngineQuaternion yawed = (yaw * navigation.rotation).normalized;
        EngineVector3 right = new EngineVector3(1, 0, 0).Transform(yawed).normalized;
        navigation.rotation = ApplyConstrainedPitch(yawed, right, worldUp, -mouseDelta.Y * sensitivity);
        navigation.mode = EditorViewportNavigationMode.Orbit;
        EngineVector3 forward = new EngineVector3(0, 0, 1).Transform(navigation.rotation);
        navigation.position = navigation.pivot - forward * navigation.focusDistance;
    }

    /// <summary>
    /// Rotates and moves the camera in free-look mode.
    /// </summary>
    /// <param name="navigation">
    /// The viewport's current camera state.
    /// </param>
    /// <param name="profile">
    /// The active contributor's navigation profile.
    /// </param>
    /// <param name="mouseDelta">
    /// The logical-pixel pointer delta.
    /// </param>
    /// <param name="axes">
    /// Movement along local right, world up, and local forward.
    /// </param>
    /// <param name="fast">
    /// Whether to apply the profile's fast movement multiplier.
    /// </param>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    public void Fly(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        Vector2 mouseDelta,
        EngineVector3 axes,
        bool fast,
        float deltaTime
    ) {
        var rotations = new Inno.Core.Mathematics.RotationFactory();
        float sensitivity = GetPositive(profile.rotationSensitivity, 0.005f);
        EngineVector3 worldUp = GetWorldUp(profile);
        EngineQuaternion yaw = rotations.CreateFromAxisAngle(worldUp, -mouseDelta.X * sensitivity);
        EngineQuaternion yawed = (yaw * navigation.rotation).normalized;
        EngineVector3 right = new EngineVector3(1, 0, 0).Transform(yawed).normalized;
        navigation.rotation = ApplyConstrainedPitch(yawed, right, worldUp, -mouseDelta.Y * sensitivity);
        navigation.mode = EditorViewportNavigationMode.Fly;
        EngineVector3 forward = new EngineVector3(0, 0, 1).Transform(navigation.rotation);
        right = new EngineVector3(1, 0, 0).Transform(navigation.rotation);
        EngineVector3 movement = right * axes.x + worldUp * axes.y + forward * axes.z;
        if (movement.LengthSquared() > 0.000001f)
        {
            float multiplier = fast ? GetPositive(profile.fastMovementMultiplier, 4f) : 1f;
            navigation.position += movement.normalized * navigation.movementSpeed * multiplier * MathF.Max(0f, deltaTime);
            navigation.pivot = navigation.position + forward * navigation.focusDistance;
        }
    }

    /// <summary>
    /// Magnifies the view around the cursor in orthographic projection or around the pivot in perspective projection.
    /// </summary>
    /// <param name="navigation">
    /// The viewport's current camera state.
    /// </param>
    /// <param name="profile">
    /// The active contributor's navigation profile.
    /// </param>
    /// <param name="wheel">
    /// Logical wheel units.
    /// </param>
    /// <param name="normalizedPointer">
    /// The pointer position as a fraction of the viewport extent, measured from its top left.
    /// </param>
    /// <param name="aspect">
    /// The positive width-to-height ratio.
    /// </param>
    public void Zoom(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        float wheel,
        Vector2 normalizedPointer,
        float aspect
    ) {
        float zoomSensitivity = GetPositive(profile.zoomSensitivity, 0.16f);
        if (navigation.projection == EditorViewportProjection.Orthographic)
        {
            float normalizedX = Math.Clamp(normalizedPointer.X, 0f, 1f);
            float normalizedY = Math.Clamp(normalizedPointer.Y, 0f, 1f);
            float previousSize = navigation.orthographicSize;
            EngineVector3 previousOffset = GetViewportOffset(normalizedX, normalizedY, previousSize, aspect, navigation.rotation);
            float minimumSize = GetPositive(profile.minimumOrthographicSize, 0.001f);
            float maximumSize = MathF.Max(minimumSize, GetPositive(profile.maximumOrthographicSize, 100000f));
            float nextSize = Math.Clamp(
                previousSize / m_editorPlanarNavigation.WheelFactor(wheel, zoomSensitivity),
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
            navigation.focusDistance / m_editorPlanarNavigation.WheelFactor(wheel, zoomSensitivity),
            minimumDistance,
            maximumDistance
        );
        EngineVector3 direction = new EngineVector3(0, 0, 1).Transform(navigation.rotation);
        navigation.position = navigation.pivot - direction * navigation.focusDistance;
    }

    /// <summary>
    /// Fits the specified bounds in the view.
    /// </summary>
    /// <param name="navigation">
    /// The viewport's current camera state.
    /// </param>
    /// <param name="profile">
    /// The active contributor's navigation profile.
    /// </param>
    /// <param name="focus">
    /// The bounds to fit.
    /// </param>
    public void Frame(
        EditorViewportNavigationState navigation,
        EditorViewportNavigationProfile profile,
        EditorViewportFocusBounds focus
    ) {
        float padding = GetPositive(profile.framePadding, 1.25f);
        float radius = MathF.Max(focus.radius, 0.01f);
        navigation.pivot = focus.center;
        EngineVector3 forward = new EngineVector3(0, 0, 1).Transform(navigation.rotation);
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

    private EngineQuaternion ApplyConstrainedPitch(
        EngineQuaternion yawed,
        EngineVector3 right,
        EngineVector3 worldUp,
        float angle
    ) {
        var rotations = new Inno.Core.Mathematics.RotationFactory();
        EngineQuaternion pitch = rotations.CreateFromAxisAngle(right, angle);
        EngineQuaternion candidate = (pitch * yawed).normalized;
        EngineVector3 forward = new EngineVector3(0, 0, 1).Transform(candidate).normalized;
        return MathF.Abs(forward.Dot(worldUp)) < 0.999f ? candidate : yawed;
    }

    private EngineVector3 GetWorldUp(EditorViewportNavigationProfile profile)
        => profile.worldUp.LengthSquared() > 0.000001f ? profile.worldUp.normalized : new EngineVector3(0, 1, 0);

    private float GetPositive(
        float value,
        float fallback
    ) => float.IsFinite(value) && value > 0f ? value : fallback;

    private EngineVector3 GetViewportOffset(
        float normalizedX,
        float normalizedY,
        float halfHeight,
        float aspect,
        EngineQuaternion rotation
    ) {
        var local = new EngineVector3((normalizedX * 2f - 1f) * halfHeight * aspect, (1f - normalizedY * 2f) * halfHeight, 0f);
        return local.Transform(rotation);
    }
}
