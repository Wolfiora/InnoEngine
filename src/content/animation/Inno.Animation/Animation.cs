using System;

namespace Inno.Animation;

/// <summary>
/// Provides script-friendly animation control through the current runtime context.
/// </summary>
public static class Animation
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
    public static AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target
    ) => AnimationExecutionContext.current.Play(clip, target);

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
    public static AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target
    ) => AnimationExecutionContext.current.Play(controller, target);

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
    /// Playback and blend options.
    /// </param>
    /// <returns>
    /// A generation-checked playback handle.
    /// </returns>
    public static AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target,
        AnimationPlayOptions options
    ) => AnimationExecutionContext.current.Play(clip, target, options);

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
    public static AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target,
        AnimationPlayOptions options
    ) => AnimationExecutionContext.current.Play(controller, target, options);

    /// <summary>
    /// Stops one live playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle to stop.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the playback was live.
    /// </returns>
    public static bool Stop(AnimationPlaybackHandle handle) => AnimationExecutionContext.current.Stop(handle);

    /// <summary>
    /// Pauses one live playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle to pause.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the state changed.
    /// </returns>
    public static bool Pause(AnimationPlaybackHandle handle) => AnimationExecutionContext.current.Pause(handle);

    /// <summary>
    /// Resumes one paused playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle to resume.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the state changed.
    /// </returns>
    public static bool Resume(AnimationPlaybackHandle handle) => AnimationExecutionContext.current.Resume(handle);

    /// <summary>
    /// Seeks one live playback to a clip-local time.
    /// </summary>
    /// <param name="handle">
    /// Playback handle to seek.
    /// </param>
    /// <param name="time">
    /// Clip-local time in seconds.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle was live.
    /// </returns>
    public static bool Seek(
        AnimationPlaybackHandle handle,
        float time
    ) => AnimationExecutionContext.current.Seek(handle, time);

    /// <summary>
    /// Tries to read one live playback's state and position.
    /// </summary>
    /// <param name="handle">
    /// Playback handle to query.
    /// </param>
    /// <param name="state">
    /// Receives current playback state.
    /// </param>
    /// <param name="time">
    /// Receives clip-local time in seconds, using the dominant motion for a controller.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle was live.
    /// </returns>
    public static bool TryGetState(
        AnimationPlaybackHandle handle,
        out AnimationPlaybackState state,
        out float time
    ) => AnimationExecutionContext.current.TryGetState(handle, out state, out time);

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
    public static bool TryGetControllerStatus(
        AnimationPlaybackHandle handle,
        out AnimationControllerStatus status
    ) => AnimationExecutionContext.current.TryGetControllerStatus(handle, out status);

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
    public static bool TryGetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out bool value
    ) => AnimationExecutionContext.current.TryGetBool(handle, parameterID, out value);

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
    public static bool TryGetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out float value
    ) => AnimationExecutionContext.current.TryGetFloat(handle, parameterID, out value);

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
    public static bool SetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        bool value
    ) => AnimationExecutionContext.current.SetBool(handle, parameterID, value);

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
    public static bool SetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        float value
    ) => AnimationExecutionContext.current.SetFloat(handle, parameterID, value);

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
    public static bool Trigger(
        AnimationPlaybackHandle handle,
        Guid parameterID
    ) => AnimationExecutionContext.current.Trigger(handle, parameterID);
}
