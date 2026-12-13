using System;
using Inno.Audio;

namespace Inno.Adapter.Audio.MiniAudio;

/// <summary>
/// Supplies the MiniAudio implementation through the neutral audio creation boundary.
/// </summary>
public sealed class MiniAudioBackendProvider : AudioBackendProvider
{
    /// <summary>
    /// Creates an explicitly composed registration for the bundled implementation.
    /// </summary>
    public MiniAudioBackendProvider()
        : base(AudioBackendID.miniAudio) {}

    /// <summary>
    /// Gets the host permission check for starting hardware playback, or null for immediate playback.
    /// </summary>
    public Func<bool>? canStartPlayback { get; init; }

    /// <inheritdoc/>
    public override IAudioDevice CreateDevice(AudioBackendOptions options)
        => new MiniAudioDevice(new MiniAudioDeviceOptions
        {
            noDevice = options.noDevice,
            canStartPlayback = canStartPlayback
        });
}
