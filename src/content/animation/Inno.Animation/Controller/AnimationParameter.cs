using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Defines an input to animation transitions or blend trees.
/// </summary>
public struct AnimationParameter
{
    /// <summary>
    /// Creates a Boolean parameter with a new identity.
    /// </summary>
    public AnimationParameter() {}

    /// <summary>
    /// Gets or sets the stable parameter identity.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    [SerializableProperty]
    public string name { get; set; } = "Parameter";

    /// <summary>
    /// Gets or sets whether the parameter holds a floating-point value.
    /// </summary>
    [SerializableProperty]
    public bool isFloat { get; set; }

    /// <summary>
    /// Gets or sets whether a Boolean parameter is armed explicitly and consumed by a transition.
    /// </summary>
    [SerializableProperty]
    public bool isTrigger { get; set; }

    /// <summary>
    /// Gets or sets the initial value of a Boolean parameter.
    /// </summary>
    [SerializableProperty]
    public bool defaultBool { get; set; }

    /// <summary>
    /// Gets or sets the initial value of a floating-point parameter.
    /// </summary>
    [SerializableProperty]
    public float defaultFloat { get; set; }
}
