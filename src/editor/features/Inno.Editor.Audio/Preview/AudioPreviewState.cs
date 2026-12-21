using Inno.Audio;

namespace Inno.Editor.Audio;

/// <summary>
/// Describes the current audition without granting access to its playback lease.
/// </summary>
/// <param name="path">
/// The current clip path, if any.
/// </param>
/// <param name="state">
/// Current voice state.
/// </param>
/// <param name="duration">
/// Clip duration in seconds.
/// </param>
/// <param name="canControl">
/// Whether the decoder supports pause and seek.
/// </param>
/// <param name="blocker">
/// The current reason playback is unavailable.
/// </param>
public sealed record AudioPreviewState(
    string? path,
    AudioPlaybackState state,
    double? duration,
    bool canControl,
    string? blocker
);
