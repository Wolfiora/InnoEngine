using System;
using System.Collections.Generic;
using Inno.Animation;
using Inno.Core.Serialization;

namespace Inno.Editor.Animation;

/// <summary>
/// Replaces one or more sections of an open animation draft in a single history entry.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent Animation asset identity.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the expected draft revision for optimistic concurrency.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets a replacement default state ID, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public Guid? defaultState { get; set; }

    /// <summary>
    /// Gets or sets the replacement motions, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public AnimationMotion[]? motions { get; set; }

    /// <summary>
    /// Gets or sets the replacement states, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public AnimationState[]? states { get; set; }

    /// <summary>
    /// Gets or sets the replacement ordered transitions, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public AnimationTransition[]? transitions { get; set; }

    /// <summary>
    /// Gets or sets the replacement parameters, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public HashSet<AnimationParameter>? parameters { get; set; }

    /// <summary>
    /// Gets or sets the replacement blend trees, or null to keep the current value.
    /// </summary>
    [SerializableProperty]
    public AnimationBlendTree[]? blendTrees { get; set; }
}
