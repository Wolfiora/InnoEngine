namespace Inno.Animation;

/// <summary>
/// Exposes an animation controller playing on a runtime scene component.
/// </summary>
public interface IAnimationControllerPlayer
{
    /// <summary>
    /// Gets the animation currently assigned to the component.
    /// </summary>
    AnimationAsset? controller { get; }

    /// <summary>
    /// Gets the current runtime state and transition.
    /// </summary>
    AnimationControllerStatus playbackStatus { get; }

    /// <summary>
    /// Reads the held extension key from the current playback.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding to sample.
    /// </param>
    /// <param name="key">
    /// Receives the held key, or null when playback has not reached the first key.
    /// </param>
    /// <returns>
    /// Whether the active motion supplies the binding.
    /// </returns>
    bool TrySampleExtension(
        string bindingID,
        out AnimationExtensionKey? key
    );

    /// <summary>
    /// Reads the current extension segment. Players with discrete sampling expose only the held key.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding to sample.
    /// </param>
    /// <param name="segment">
    /// Receives the current extension interval or held key.
    /// </param>
    /// <returns>
    /// Whether the active motion supplies the binding.
    /// </returns>
    bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        bool found = TrySampleExtension(bindingID, out AnimationExtensionKey? key);
        segment = new AnimationExtensionSegment(key, null, 0f);
        return found;
    }
}
