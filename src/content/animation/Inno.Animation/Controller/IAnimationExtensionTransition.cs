namespace Inno.Animation;

/// <summary>
/// Applies provider-defined transitions between extension keys.
/// </summary>
public interface IAnimationExtensionTransition
{
    /// <summary>
    /// Attempts to apply the segment's transition to a target.
    /// </summary>
    /// <param name="target">
    /// The target the provider resolves and updates.
    /// </param>
    /// <param name="segment">
    /// The adjacent keys, provider-defined transition ID and progress sampled from the authored curve.
    /// </param>
    /// <returns>
    /// True if the provider applied the transition. Return false without changing the target if the transition is unsupported.
    /// </returns>
    bool TryApplySegment(
        AnimationTarget target,
        AnimationExtensionSegment segment
    );
}
