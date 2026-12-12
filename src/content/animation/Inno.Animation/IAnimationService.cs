using System;

namespace Inno.Animation;

/// <summary>
/// Defines backend-neutral animation playback and control for one isolated runtime session.
/// </summary>
public interface IAnimationService
{
    /// <summary>
    /// Starts one clip with default playback options.
    /// </summary>
    /// <param name="clip">
    /// Valid imported animation clip.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <returns>
    /// A generation-checked playback handle.
    /// </returns>
    AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target
    );

    /// <summary>
    /// Starts a controller at its authored default state and parameter values with default playback options.
    /// </summary>
    /// <param name="controller">
    /// The validated controller definition, captured when playback starts.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <returns>
    /// A generation-checked handle owned by this session.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The controller definition is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The target or playback options are invalid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The definition is missing or invalid, or no playback slot is available.
    /// </exception>
    AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target
    );

    /// <summary>
    /// Starts one clip with explicit playback options.
    /// </summary>
    /// <param name="clip">
    /// Valid imported animation clip.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <param name="options">
    /// Playback clock, speed, blend, layer, and looping policy.
    /// </param>
    /// <returns>
    /// A generation-checked playback handle.
    /// </returns>
    AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target,
        AnimationPlayOptions options
    );

    /// <summary>
    /// Starts one independent controller instance with explicit playback options.
    /// </summary>
    /// <param name="controller">
    /// The validated controller definition, captured when playback starts.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <param name="options">
    /// Session clock, speed, weight and layer. Individual motions own their looping rules.
    /// </param>
    /// <returns>
    /// A generation-checked handle owned by this session.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The controller definition is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The target or playback options are invalid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The definition is missing or invalid, or no playback slot is available.
    /// </exception>
    AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target,
        AnimationPlayOptions options
    );

    /// <summary>
    /// Stops one live playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle from this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live playback was stopped.
    /// </returns>
    bool Stop(AnimationPlaybackHandle handle);

    /// <summary>
    /// Pauses one live playback at its current position.
    /// </summary>
    /// <param name="handle">
    /// Playback handle from this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the playback state changed.
    /// </returns>
    bool Pause(AnimationPlaybackHandle handle);

    /// <summary>
    /// Resumes one paused playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle from this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the playback state changed.
    /// </returns>
    bool Resume(AnimationPlaybackHandle handle);

    /// <summary>
    /// Seeks one live playback to a clip-local time.
    /// </summary>
    /// <param name="handle">
    /// Playback handle from this runtime generation.
    /// </param>
    /// <param name="time">
    /// Finite clip-local time in seconds, clamped to the clip duration.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle was live and the position was updated.
    /// </returns>
    bool Seek(
        AnimationPlaybackHandle handle,
        float time
    );

    /// <summary>
    /// Tries to read one live playback's state and position.
    /// </summary>
    /// <param name="handle">
    /// Playback handle from this runtime generation.
    /// </param>
    /// <param name="state">
    /// Receives the current playback state when successful.
    /// </param>
    /// <param name="time">
    /// Receives the current clip-local time in seconds when successful, using the dominant motion for a controller.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle still identifies a live playback.
    /// </returns>
    bool TryGetState(
        AnimationPlaybackHandle handle,
        out AnimationPlaybackState state,
        out float time
    );

    /// <summary>
    /// Reads the current controller state and transition snapshot.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="status">
    /// Receives the current controller state and transition, or the default value on failure.
    /// </param>
    /// <returns>
    /// True for a live controller playback.
    /// </returns>
    bool TryGetControllerStatus(
        AnimationPlaybackHandle handle,
        out AnimationControllerStatus status
    );

    /// <summary>
    /// Reads a Boolean parameter from one playing or paused controller.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="parameterID">
    /// The authored Boolean parameter identity.
    /// </param>
    /// <param name="value">
    /// Receives the current value, or false on failure.
    /// </param>
    /// <returns>
    /// True when the handle and Boolean parameter are valid.
    /// </returns>
    bool TryGetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out bool value
    );

    /// <summary>
    /// Reads a floating-point parameter from one playing or paused controller.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="parameterID">
    /// The authored floating-point parameter identity.
    /// </param>
    /// <param name="value">
    /// Receives the current value, or zero on failure.
    /// </param>
    /// <returns>
    /// True when the handle and floating-point parameter are valid.
    /// </returns>
    bool TryGetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out float value
    );

    /// <summary>
    /// Sets a Boolean parameter in one controller instance.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="parameterID">
    /// The authored Boolean parameter identity.
    /// </param>
    /// <param name="value">
    /// The new parameter value.
    /// </param>
    /// <returns>
    /// True when the handle and Boolean parameter are valid.
    /// </returns>
    bool SetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        bool value
    );

    /// <summary>
    /// Sets a finite floating-point parameter in one controller instance.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="parameterID">
    /// The authored floating-point parameter identity.
    /// </param>
    /// <param name="value">
    /// The finite parameter value.
    /// </param>
    /// <returns>
    /// True when the handle, parameter and value are valid.
    /// </returns>
    bool SetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        float value
    );

    /// <summary>
    /// Arms a trigger until a transition consumes it.
    /// </summary>
    /// <param name="handle">
    /// The session-owned playback handle.
    /// </param>
    /// <param name="parameterID">
    /// The authored trigger parameter identity.
    /// </param>
    /// <returns>
    /// True when the handle and trigger parameter are valid.
    /// </returns>
    bool Trigger(
        AnimationPlaybackHandle handle,
        Guid parameterID
    );
}
