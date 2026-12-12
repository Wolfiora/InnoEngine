using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Identifies the motion evaluated at one blend tree threshold.
/// </summary>
public struct AnimationBlendChild
{
    /// <summary>
    /// Gets or sets the embedded motion ID.
    /// </summary>
    [SerializableProperty]
    public Guid motionID { get; set; }

    /// <summary>
    /// Gets or sets the finite input value at which the motion has full weight.
    /// </summary>
    [SerializableProperty]
    public float threshold { get; set; }
}
