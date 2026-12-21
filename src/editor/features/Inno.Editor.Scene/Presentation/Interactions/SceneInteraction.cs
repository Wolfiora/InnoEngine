using System;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

internal sealed class SceneInteraction : ISerializable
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
    /// Input event phase for the active Scene tool.
    /// </summary>
    [SerializableProperty]
    public EditorSceneInputPhase phase { get; set; }

    /// <summary>
    /// Horizontal position in logical viewport units.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; }

    /// <summary>
    /// Vertical position in logical viewport units.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; }

    /// <summary>
    /// Stable pointer identity for the duration of the gesture.
    /// </summary>
    [SerializableProperty]
    public int pointerID { get; set; }

    /// <summary>
    /// Device that produced the pointer event.
    /// </summary>
    [SerializableProperty]
    public EditorScenePointerDevice device { get; set; }

    /// <summary>
    /// Button whose state changed, if applicable.
    /// </summary>
    [SerializableProperty]
    public MouseButton? button { get; set; }

    /// <summary>
    /// Buttons held after this event.
    /// </summary>
    [SerializableProperty]
    public EditorScenePointerButtons buttons { get; set; }

    /// <summary>
    /// Horizontal wheel delta.
    /// </summary>
    [SerializableProperty]
    public float wheelX { get; set; }

    /// <summary>
    /// Vertical wheel delta.
    /// </summary>
    [SerializableProperty]
    public float wheelY { get; set; }

    /// <summary>
    /// Physical key associated with a keyboard event.
    /// </summary>
    [SerializableProperty]
    public KeyCode key { get; set; }

    /// <summary>
    /// Modifier keys held for this event.
    /// </summary>
    [SerializableProperty]
    public KeyModifier modifiers { get; set; }

    /// <summary>
    /// Whether the key event is an automatic repeat.
    /// </summary>
    [SerializableProperty]
    public bool repeat { get; set; }
}
