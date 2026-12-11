using System;
using Inno.Animation;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Runtime;

/// <summary>
/// Plays an animation controller's local Transform bindings on the owning object.
/// </summary>
[StableTypeID("a63fea47-1abc-43c7-89a9-76ab8872adbc")]
public sealed class TransformAnimator : GameBehavior, IAnimationControllerPlayer
{
    private AnimationControllerPlayback? m_playback;
    private AnimationAsset? m_controller;

    /// <summary>
    /// Gets or assigns the controller, resetting playback to the default state.
    /// </summary>
    [SerializableProperty]
    public AnimationAsset? controller
    {
        get => m_controller;
        set
        {
            if (!ReferenceEquals(m_controller, value))
            {
                m_controller = value;
                m_playback = null;
            }
        }
    }

    /// <inheritdoc/>
    public AnimationControllerStatus playbackStatus => m_playback?.status ?? default;

    /// <summary>
    /// Updates a Boolean input to the running controller.
    /// </summary>
    /// <param name="parameter">
    /// The stable identity of the Boolean parameter.
    /// </param>
    /// <param name="value">
    /// The new Boolean value.
    /// </param>
    /// <returns>
    /// Whether the controller accepted the value.
    /// </returns>
    public bool SetBool(
        Guid parameter,
        bool value
    ) => GetPlayback()?.SetBool(parameter, value) == true;

    /// <summary>
    /// Updates a floating-point input to the running controller.
    /// </summary>
    /// <param name="parameter">
    /// The stable identity of the floating-point parameter.
    /// </param>
    /// <param name="value">
    /// The new floating-point value.
    /// </param>
    /// <returns>
    /// Whether the controller accepted the value.
    /// </returns>
    public bool SetFloat(
        Guid parameter,
        float value
    ) => GetPlayback()?.SetFloat(parameter, value) == true;

    /// <inheritdoc/>
    public bool TrySampleExtension(
        string bindingID,
        out AnimationExtensionKey? key
    ) {
        key = null;
        return m_playback?.TrySampleExtension(bindingID, out key) == true;
    }

    /// <inheritdoc/>
    public bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        segment = default;
        return m_playback?.TrySampleExtensionSegment(bindingID, out segment) == true;
    }

    /// <inheritdoc/>
    protected override void Update()
    {
        if (GetPlayback() is { } playback)
        {
            playback.Advance(Time.deltaTime);
            TransformAnimationBindings.Apply(gameObject.transform, playback);
        }
    }

    /// <inheritdoc/>
    protected override void Reset()
    {
        m_controller = null;
        m_playback = null;
        base.Reset();
    }

    private AnimationControllerPlayback? GetPlayback()
        => m_controller is { isMissing: false } asset ? m_playback ??= new AnimationControllerPlayback(asset) : null;
}
