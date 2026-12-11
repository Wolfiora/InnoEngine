using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Maps one floating-point parameter to neighboring motion samples.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationBlendTree : ISerializable
{
    /// <summary>
    /// Gets or sets the identity used by a state to select this tree.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    [SerializableProperty]
    public string name { get; set; } = "Blend Tree";

    /// <summary>
    /// Gets or sets the floating-point parameter ID, or empty for an unconfigured tree.
    /// </summary>
    [SerializableProperty]
    public Guid parameterID { get; set; }

    /// <summary>
    /// Gets or sets the children, in ascending threshold order.
    /// </summary>
    [SerializableProperty]
    public AnimationBlendChild[] children { get; set; } = [];

    internal void Validate(
        HashSet<Guid> motionIDs,
        IReadOnlyDictionary<Guid, bool> parameterKinds
    ) {
        if (children is null)
        {
            throw new InvalidOperationException("Blend tree children cannot be null.");
        }
        bool isConfigured = parameterID != Guid.Empty || children.Length > 0;
        if (isConfigured && (!parameterKinds.TryGetValue(parameterID, out bool isFloat) || !isFloat))
        {
            throw new InvalidOperationException("A configured blend tree requires a floating-point parameter.");
        }
        float previous = float.NegativeInfinity;
        foreach (AnimationBlendChild child in children)
        {
            if (!motionIDs.Contains(child.motionID) || !float.IsFinite(child.threshold) || child.threshold <= previous)
            {
                throw new InvalidOperationException("Blend tree children require existing motions and distinct ordered thresholds.");
            }
            previous = child.threshold;
        }
    }
}
