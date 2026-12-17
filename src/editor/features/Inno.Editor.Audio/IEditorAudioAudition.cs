using System;
using System.Collections.Generic;
using Inno.Audio;

namespace Inno.Editor.Audio;

/// <summary>
/// Owns the detached audio endpoint for one Edit project. Use on the Editor owner thread.
/// </summary>
public interface IEditorAudioAudition : IDisposable
{
    /// <summary>
    /// Gets the current status of the saved mixer audition, if requested.
    /// </summary>
    string? mixerStatus { get; }

    /// <summary>
    /// Gets the current admission blocker for the committed asset, if known.
    /// </summary>
    /// <param name="asset">
    /// The asset's persistent identity.
    /// </param>
    /// <returns>
    /// The current admission blocker, if any.
    /// </returns>
    string? GetBlocker(Guid asset);

    /// <summary>
    /// Queues a committed clip and returns its Editor-side lease, or empty on rejection.
    /// </summary>
    /// <param name="clip">
    /// Persistent identity of the committed clip.
    /// </param>
    /// <returns>
    /// The new preview lease identity.
    /// </returns>
    Guid Play(AudioClipAsset clip);

    /// <summary>
    /// Queues a committed mixer without starting a scene.
    /// </summary>
    /// <param name="mixer">
    /// Persistent identity of the committed mixer.
    /// </param>
    /// <returns>
    /// Whether the candidate was queued.
    /// </returns>
    bool ApplyMixer(AudioMixerAsset mixer);

    /// <summary>
    /// Reads state only for the matching preview lease.
    /// </summary>
    /// <param name="lease">
    /// The editor-side preview lease identity.
    /// </param>
    /// <returns>
    /// The observed playback state.
    /// </returns>
    AudioPlaybackState GetState(Guid lease);

    /// <summary>
    /// Reads the active worker's detached mixer snapshot.
    /// </summary>
    /// <returns>
    /// The current device, statistics, and bus controls, when available.
    /// </returns>
    (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixer();

    /// <summary>
    /// Stops playback only when the lease still matches.
    /// </summary>
    /// <param name="lease">
    /// The editor-side preview lease identity.
    /// </param>
    void Stop(Guid lease);

    /// <summary>
    /// Revokes stale imports or compilation.
    /// </summary>
    void Update();

    /// <summary>
    /// Revokes and retires the entire audition generation.
    /// </summary>
    void Revoke();

    /// <summary>
    /// Revokes audition and polls for completed retirement without waiting on the owner thread.
    /// </summary>
    /// <returns>
    /// True when no audition worker or pack borrower remains.
    /// </returns>
    bool TryQuiesce();
}
