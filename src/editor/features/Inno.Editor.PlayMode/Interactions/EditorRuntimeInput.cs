using System;
using Inno.Core.Input;
using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Describes one virtual device event or focus operation for <c>runtime/input</c>; only the members used by
/// <see cref="kind"/> are read.
/// </summary>
public sealed class EditorRuntimeInput : ISerializable
{
    /// <summary>
    /// Gets or sets the device event or focus operation to perform.
    /// </summary>
    [SerializableProperty]
    public EditorRuntimeInputKind kind { get; set; }

    /// <summary>
    /// Gets or sets the renderer-owned generation reported by the target query.
    /// Focus acquisition and injected events must use the current nonzero generation; focus release is always allowed.
    /// </summary>
    [SerializableProperty]
    public ulong outputGeneration { get; set; }

    /// <summary>
    /// Gets or sets the key of a key event.
    /// </summary>
    [SerializableProperty]
    public KeyCode key { get; set; }

    /// <summary>
    /// Gets or sets the button of a pointer button event.
    /// </summary>
    [SerializableProperty]
    public MouseButton button { get; set; }

    /// <summary>
    /// Gets or sets the horizontal pointer position or scroll offset.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; }

    /// <summary>
    /// Gets or sets the vertical pointer position or scroll offset.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; }

    /// <summary>
    /// Gets or sets the committed text of a text event.
    /// </summary>
    [SerializableProperty]
    public string text { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the caller-chosen connection identity of a virtual gamepad.
    /// </summary>
    [SerializableProperty]
    public Guid gamepad { get; set; }

    /// <summary>
    /// Gets or sets the gamepad control of a value event.
    /// </summary>
    [SerializableProperty]
    public GamepadControl control { get; set; }

    /// <summary>
    /// Gets or sets the normalized gamepad control value.
    /// </summary>
    [SerializableProperty]
    public double value { get; set; }
}
