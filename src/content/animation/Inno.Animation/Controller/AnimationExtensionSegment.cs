using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Describes the adjacent authored keys and progress for a provider-owned track.
/// </summary>
public readonly struct AnimationExtensionSegment
{
    internal AnimationExtensionSegment(
        AnimationExtensionKey? left,
        AnimationExtensionKey? right,
        float progress
    ) {
        this.left = left;
        this.right = right;
        this.progress = progress;
    }

    /// <summary>
    /// Gets the active key, or null before the first key.
    /// </summary>
    [SerializableProperty]
    public AnimationExtensionKey? left { get; internal init; }

    /// <summary>
    /// Gets the following key, or null after the final key.
    /// </summary>
    [SerializableProperty]
    public AnimationExtensionKey? right { get; internal init; }

    /// <summary>
    /// Gets progress from zero to one between the adjacent keys, or zero outside a segment.
    /// </summary>
    [SerializableProperty]
    public float progress { get; internal init; }

    /// <summary>
    /// Gets the provider's outgoing transition ID for this segment, or null for hold.
    /// </summary>
    public string? transitionID => right is not null && left?.outgoingCurve is not null ? left.outgoingTransitionID : null;

    /// <summary>
    /// Gets the authored transition progress, or zero when the active key is held.
    /// </summary>
    public float transitionProgress => transitionID is not null ? left!.outgoingCurve!.Value.Evaluate(progress) : 0f;

    /// <summary>
    /// Applies a provider-defined transition when supported, falling back to the active key.
    /// </summary>
    /// <param name="target">
    /// The target passed to either provider operation.
    /// </param>
    /// <param name="applyKey">
    /// The discrete key operation. An active key with a null payload represents an explicit clear.
    /// </param>
    /// <param name="transition">
    /// The optional provider that implements custom transitions.
    /// </param>
    /// <returns>
    /// Whether either operation applied a value. Neither operation is called before the first key.
    /// </returns>
    public bool TryApply(
        AnimationTarget target,
        Func<AnimationTarget, AnimationExtensionKey, bool> applyKey,
        IAnimationExtensionTransition? transition = null
    ) {
        ArgumentNullException.ThrowIfNull(applyKey);
        return left is { } key && (
            transitionID is not null && transition?.TryApplySegment(target, this) == true || applyKey(target, key)
        );
    }
}
