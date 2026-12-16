using System;
using System.Collections.Generic;

namespace Inno.Audio.Runtime;

/// <summary>
/// Coordinates playback state with the device shared by the application.
/// </summary>
internal interface IAudioOutputClient
{
    /// <summary>
    /// Gets the current mixer used to prepare a replacement device.
    /// </summary>
    AudioMixerOwner mixer { get; }

    /// <summary>
    /// Delivers a completed device voice to its playback owner.
    /// </summary>
    /// <param name="completion">
    /// A completion dequeued from the shared device.
    /// </param>
    /// <returns>
    /// True when this client owned the voice.
    /// </returns>
    bool RouteCompletion(AudioDeviceCompletion completion);

    /// <summary>
    /// Releases resources tied to the previous device before a replacement is installed.
    /// </summary>
    /// <returns>
    /// Completed release failures to report after attempting each client.
    /// </returns>
    List<Exception> RetireOutput();

    /// <summary>
    /// Reconnects playback to a prepared device and mixer.
    /// </summary>
    /// <param name="replacement">
    /// The new shared device.
    /// </param>
    /// <param name="replacementMixer">
    /// The mixer prepared for this client.
    /// </param>
    void InstallOutput(
        IAudioDevice replacement,
        AudioMixerOwner replacementMixer
    );

    /// <summary>
    /// Attempts to replace a lost device for all connected clients.
    /// </summary>
    /// <param name="deviceFactory">
    /// Creates a replacement device.
    /// </param>
    /// <returns>
    /// True when a working device is available.
    /// </returns>
    bool TryRecoverDevice(Func<IAudioDevice> deviceFactory);
}
