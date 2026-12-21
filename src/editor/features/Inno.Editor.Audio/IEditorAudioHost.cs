using System;
using System.Collections.Generic;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.Audio;

/// <summary>
/// Coordinates audio runtime generations for Edit and local Preview sessions.
/// </summary>
public interface IEditorAudioHost : IDisposable
{
    /// <summary>
    /// Gets the borrowed isolated audition endpoint, or null when this host only supports local preview.
    /// </summary>
    IEditorAudioAudition? audition { get; }

    /// <summary>
    /// Stops the current local voice before the isolated audition endpoint takes over playback.
    /// </summary>
    void ReleaseLocalPreview();

    /// <summary>
    /// Returns the Edit transport only while the caller still owns this live preview voice.
    /// </summary>
    /// <param name="session">
    /// Session that issued the voice.
    /// </param>
    /// <param name="voice">
    /// Voice returned by PlayPreview.
    /// </param>
    /// <returns>
    /// The audio service for the current voice, or null after replacement.
    /// </returns>
    IAudioService? GetPreviewTransport(
        RuntimeSession session,
        AudioVoiceHandle voice
    );

    /// <summary>
    /// Releases the audition and restores the Edit mix.
    /// </summary>
    /// <param name="session">
    /// The owning Edit session.
    /// </param>
    void StopMixerAudition(RuntimeSession session);

    /// <summary>
    /// Creates the reusable factory that contributes audio runtimes to local Editor sessions.
    /// </summary>
    /// <param name="session">
    /// The Edit or local Preview session being composed.
    /// </param>
    /// <returns>
    /// A factory whose features are owned and released by their runtime sessions.
    /// </returns>
    AudioBackend CreateBackend(RuntimeSession session);

    /// <summary>
    /// Captures the authoring content source for the supplied session.
    /// </summary>
    /// <param name="session">
    /// The local session whose scenes provide the read scope.
    /// </param>
    /// <returns>
    /// The bounded authoring content source.
    /// </returns>
    IRuntimeContent CreateContent(RuntimeSession session);

    /// <summary>
    /// Binds the script-facing <see cref="Audio"/> façade to one session's audio runtime.
    /// </summary>
    /// <param name="session">
    /// Session whose feature pipeline owns an active Editor audio generation.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope.
    /// </returns>
    IDisposable EnterExecutionScope(RuntimeSession session);

    /// <summary>
    /// Determines whether the host can accept a preview request for the current Edit session.
    /// </summary>
    /// <param name="session">
    /// The Edit session that would own the request.
    /// </param>
    /// <returns>
    /// True while the Edit audio generation is active and Play Mode does not own playback.
    /// </returns>
    bool CanPlayPreview(RuntimeSession session);

    /// <summary>
    /// Describes whether the selected clip can be auditioned in the active Edit session.
    /// </summary>
    /// <param name="session">
    /// The Edit session that owns the clip preview.
    /// </param>
    /// <param name="metadata">
    /// Committed clip metadata from the asset pipeline.
    /// </param>
    /// <returns>
    /// An availability message, or null when playback can be attempted.
    /// </returns>
    string? GetPreviewBlocker(
        RuntimeSession session,
        AudioClipMetadata metadata
    );

    /// <summary>
    /// Starts an Editor-owned preview voice through an active Edit session.
    /// </summary>
    /// <param name="session">
    /// Active Edit Mode session.
    /// </param>
    /// <param name="clip">
    /// Imported audio clip to preview.
    /// </param>
    /// <param name="options">
    /// Optional playback parameters; omitted values use engine defaults.
    /// </param>
    /// <returns>
    /// The new preview voice handle, or an invalid handle when playback is unavailable.
    /// </returns>
    /// <remarks>
    /// Replaces the current Editor preview without stopping other Edit session audio.
    /// </remarks>
    AudioVoiceHandle PlayPreview(
        RuntimeSession session,
        AudioClipAsset clip,
        AudioPlayOptions? options = null
    );

    /// <summary>
    /// Stops one preview voice owned by an active Edit session.
    /// </summary>
    /// <param name="session">
    /// Active Edit Mode session.
    /// </param>
    /// <param name="voice">
    /// Preview voice to stop.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live preview was stopped.
    /// </returns>
    bool StopPreview(
        RuntimeSession session,
        AudioVoiceHandle voice
    );

    /// <summary>
    /// Reads the playback state of the current Editor-owned preview.
    /// </summary>
    /// <param name="session">
    /// The Edit session that owns the preview.
    /// </param>
    /// <param name="voice">
    /// The voice previously returned by preview playback.
    /// </param>
    /// <returns>
    /// The current playback state, or <see cref="AudioPlaybackState.Invalid"/> after ownership ends.
    /// </returns>
    AudioPlaybackState GetPreviewState(
        RuntimeSession session,
        AudioVoiceHandle voice
    );

    /// <summary>
    /// Tries to install a committed mixer in the Edit audio generation for inspection.
    /// </summary>
    /// <param name="session">
    /// The Edit session that owns the audition.
    /// </param>
    /// <param name="mixer">
    /// The committed mixer asset.
    /// </param>
    /// <returns>
    /// True when the validated mixer became active in Edit Mode.
    /// </returns>
    bool AuditionMixer(
        RuntimeSession session,
        AudioMixerAsset mixer
    );

    /// <summary>
    /// Captures detached audio device and bus state for the current Editor mode.
    /// </summary>
    /// <param name="editSession">
    /// The Edit session to observe when Play Mode is inactive.
    /// </param>
    /// <returns>
    /// The active generation's snapshot, or null when there is no active audio generation.
    /// </returns>
    (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixerState(
        RuntimeSession editSession
    );
}
