using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Defines a transition between animation states.
/// </summary>
public struct AnimationTransition
{
    /// <summary>
    /// Creates an unconnected transition with a new identity.
    /// </summary>
    public AnimationTransition() {}

    /// <summary>
    /// Gets or sets the stable transition identity.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the source state ID, or an empty ID for Any State.
    /// </summary>
    [SerializableProperty]
    public Guid from { get; set; }

    /// <summary>
    /// Gets or sets the destination state ID.
    /// </summary>
    [SerializableProperty]
    public Guid to { get; set; }

    /// <summary>
    /// Gets or sets whether the source state must reach its exit time.
    /// </summary>
    [SerializableProperty]
    public bool hasExitTime { get; set; }

    /// <summary>
    /// Gets or sets the normalized source-state exit time.
    /// </summary>
    [SerializableProperty]
    public float exitTime { get; set; } = 1f;

    /// <summary>
    /// Gets or sets the nonnegative crossfade duration in seconds.
    /// </summary>
    [SerializableProperty]
    public float durationSeconds { get; set; }

    /// <summary>
    /// Gets or sets the Boolean conditions that must all match.
    /// </summary>
    [SerializableProperty]
    public AnimationCondition[] conditions { get; set; } = [];

    internal void Validate(
        HashSet<Guid> stateIDs,
        IReadOnlyDictionary<Guid, bool> parameterKinds
    ) {
        if (from != Guid.Empty && !stateIDs.Contains(from)
            || !stateIDs.Contains(to) || from == to
            || !float.IsFinite(exitTime) || exitTime < 0f
            || !float.IsFinite(durationSeconds) || durationSeconds < 0f
            || conditions is null
        ) {
            throw new InvalidOperationException("An animation transition has an invalid endpoint, timing or condition collection.");
        }
        var tested = new HashSet<Guid>();
        foreach (AnimationCondition condition in conditions)
        {
            if (!parameterKinds.TryGetValue(condition.parameterID, out bool isFloat)
                || isFloat || !tested.Add(condition.parameterID)
            ) {
                throw new InvalidOperationException("A transition condition must use a distinct Boolean parameter.");
            }
        }
    }
}
