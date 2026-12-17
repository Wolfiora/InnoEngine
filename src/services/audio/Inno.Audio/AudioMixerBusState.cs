namespace Inno.Audio;

/// <summary>
/// Captures one active mixer bus and its current control state without exposing handles or processors.
/// </summary>
/// <param name="id">
/// The stable bus identifier.
/// </param>
/// <param name="parent">
/// The parent bus identifier, or null for the master bus.
/// </param>
/// <param name="volume">
/// Current non-negative linear gain.
/// </param>
/// <param name="muted">
/// Whether the bus is muted.
/// </param>
/// <param name="paused">
/// Whether playback is paused on this bus, including runtime suspension on the master.
/// </param>
public readonly record struct AudioMixerBusState(
    AudioBusID id,
    AudioBusID? parent,
    float volume,
    bool muted,
    bool paused
);
