using System;
using Inno.Core.Serialization;
using Inno.Editor.Rendering;

namespace Inno.Editor.Scene;

internal sealed class SceneCamera : ISerializable
{
    /// <summary>
    /// The viewport identifier from rendering/viewports.
    /// </summary>
    [SerializableProperty]
    public string viewportID { get; set; } = string.Empty;

    /// <summary>
    /// The active scene identity observed when reading this viewport.
    /// </summary>
    [SerializableProperty]
    public Guid sceneID { get; set; }

    /// <summary>
    /// Projection applied by the viewport camera.
    /// </summary>
    [SerializableProperty]
    public EditorViewportProjection projection { get; set; }

    /// <summary>
    /// Navigation mode of the viewport camera.
    /// </summary>
    [SerializableProperty]
    public EditorViewportNavigationMode mode { get; set; }

    /// <summary>
    /// World position in X, Y, Z order.
    /// </summary>
    [SerializableProperty]
    public float[] position { get; set; } = [];

    /// <summary>
    /// Orientation quaternion in X, Y, Z, W order.
    /// </summary>
    [SerializableProperty]
    public float[] rotation { get; set; } = [];

    /// <summary>
    /// Navigation pivot in X, Y, Z order.
    /// </summary>
    [SerializableProperty]
    public float[] pivot { get; set; } = [];

    /// <summary>
    /// Size of the orthographic view in world units.
    /// </summary>
    [SerializableProperty]
    public float orthographicSize { get; set; }

    /// <summary>
    /// Perspective field of view.
    /// </summary>
    [SerializableProperty]
    public float fieldOfView { get; set; }

    /// <summary>
    /// Distance to the near clipping plane.
    /// </summary>
    [SerializableProperty]
    public float nearClip { get; set; }

    /// <summary>
    /// Distance to the far clipping plane.
    /// </summary>
    [SerializableProperty]
    public float farClip { get; set; }

    /// <summary>
    /// Distance to the camera focus point.
    /// </summary>
    [SerializableProperty]
    public float focusDistance { get; set; }

    /// <summary>
    /// Movement speed used during navigation.
    /// </summary>
    [SerializableProperty]
    public float movementSpeed { get; set; }
}
