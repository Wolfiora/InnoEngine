using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Tests one Boolean animation parameter during transition evaluation.
/// </summary>
public struct AnimationCondition
{
    /// <summary>
    /// Gets or sets the parameter to test.
    /// </summary>
    [SerializableProperty]
    public Guid parameterID { get; set; }

    /// <summary>
    /// Gets or sets the expected Boolean value.
    /// </summary>
    [SerializableProperty]
    public bool value { get; set; }
}
