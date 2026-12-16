using System;

namespace Inno.Animation;

/// <summary>
/// Stores one final numeric value or provider-owned segment emitted for a stable binding identifier.
/// </summary>
public readonly record struct AnimationSample
{
    /// <summary>
    /// Creates one final animation sample.
    /// </summary>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <param name="binding">
    /// Stable target binding.
    /// </param>
    /// <param name="value">
    /// Final blended value.
    /// </param>
    public AnimationSample(
        AnimationTarget target,
        AnimationBindingID binding,
        AnimationValue value
    ) {
        if (!target.isValid)
        {
            throw new ArgumentException("A valid animation destination is required.", nameof(target));
        }
        if (!binding.isValid)
        {
            throw new ArgumentException("A valid animation binding is required.", nameof(binding));
        }
        this.binding = binding;
        this.target = target;
        this.value = value;
    }

    private AnimationSample(
        AnimationTarget target,
        AnimationBindingID binding,
        AnimationExtensionSegment segment
    ) : this(target, binding, default(AnimationValue))
    {
        this.extension = segment;
    }

    /// <summary>
    /// Gets the stable target binding.
    /// </summary>
    public AnimationBindingID binding { get; }

    /// <summary>
    /// Gets the generation-qualified destination for this sample.
    /// </summary>
    public AnimationTarget target { get; }

    /// <summary>
    /// Gets the final blended value, or the default value for an extension sample.
    /// </summary>
    public AnimationValue value { get; }

    /// <summary>
    /// Gets the borrowed extension segment, or null for a numeric sample.
    /// </summary>
    public AnimationExtensionSegment? extension { get; }

    /// <summary>
    /// Creates a borrowed sample from the selected extension track.
    /// </summary>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <param name="binding">
    /// Stable target binding.
    /// </param>
    /// <param name="segment">
    /// The selected provider-owned key interval. Its keys are borrowed for the current apply operation.
    /// </param>
    /// <returns>
    /// A sample describing the provider-owned interval.
    /// </returns>
    public static AnimationSample FromExtension(
        AnimationTarget target,
        AnimationBindingID binding,
        AnimationExtensionSegment segment
    ) => new(target, binding, segment);
}
