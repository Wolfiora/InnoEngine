using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Animation;

/// <summary>
/// A detached input change to the playback read when the gesture was submitted.
/// </summary>
public struct AnimationPlaybackParameterEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the expected controller asset identity.
    /// </summary>
    [SerializableProperty]
    public Guid controllerID { get; set; }

    /// <summary>
    /// Gets or sets the expected playback instance identity.
    /// </summary>
    [SerializableProperty]
    public Guid playbackID { get; set; }

    /// <summary>
    /// Gets or sets the exact input declaration identity.
    /// </summary>
    [SerializableProperty]
    public Guid parameterID { get; set; }

    /// <summary>
    /// Gets or sets whether this is a float input; Boolean inputs use zero or one.
    /// </summary>
    [SerializableProperty]
    public bool isFloat { get; set; }

    /// <summary>
    /// Gets or sets the last observed value.
    /// </summary>
    [SerializableProperty]
    public float before { get; set; }

    /// <summary>
    /// Gets or sets the proposed value.
    /// </summary>
    [SerializableProperty]
    public float after { get; set; }
}
