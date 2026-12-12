using System;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

/// <summary>
/// Borrows one controller instance from the active Play session during an Editor operation.
/// </summary>
public sealed class AnimationLivePlayback : IAnimationPlaybackParameters
{
    private readonly AnimationRuntime m_runtime;

    internal AnimationLivePlayback(
        AnimationRuntime runtime,
        AnimationPlaybackHandle handle,
        EditorObjectReference target
    ) {
        m_runtime = runtime;
        this.handle = handle;
        this.target = target;
    }

    /// <summary>
    /// Gets the exact playback instance observed by this operation.
    /// </summary>
    public AnimationPlaybackHandle handle { get; }

    /// <summary>
    /// Gets the live object receiving this animation.
    /// </summary>
    public EditorObjectReference target { get; }

    /// <summary>
    /// Gets the state and transition observed in the current operation.
    /// </summary>
    public AnimationControllerStatus playbackStatus
        => m_runtime.TryGetControllerStatus(handle, out AnimationControllerStatus status) ? status : default;

    /// <summary>
    /// Copies the parameter definitions captured by this playback.
    /// </summary>
    /// <returns>
    /// The detached definitions, or an empty array when playback is unavailable.
    /// </returns>
    public AnimationParameter[] GetParameters() => m_runtime.GetControllerParameters(handle);

    /// <summary>
    /// Reads a borrowed provider-owned interval for the current state of this playback.
    /// </summary>
    /// <param name="bindingID">
    /// Stable ID of the extension binding.
    /// </param>
    /// <param name="segment">
    /// Receives the selected interval.
    /// </param>
    /// <returns>
    /// True when the controller supplies the binding.
    /// </returns>
    public bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) => m_runtime.TrySampleExtension(handle, bindingID, out segment);

    /// <inheritdoc/>
    public bool TryGetBool(
        Guid parameter,
        out bool value
    ) => m_runtime.TryGetBool(handle, parameter, out value);

    /// <inheritdoc/>
    public bool TryGetFloat(
        Guid parameter,
        out float value
    ) => m_runtime.TryGetFloat(handle, parameter, out value);

    bool IAnimationPlaybackParameters.SetBool(
        Guid parameter,
        bool value
    ) => m_runtime.SetBool(handle, parameter, value);

    bool IAnimationPlaybackParameters.SetFloat(
        Guid parameter,
        float value
    ) => m_runtime.SetFloat(handle, parameter, value);
}
