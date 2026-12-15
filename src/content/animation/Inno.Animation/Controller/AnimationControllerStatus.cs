using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Reports the current state, playback time, and active transition for previews and diagnostics.
/// </summary>
/// <param name="state">
/// The active source state.
/// </param>
/// <param name="stateSeconds">
/// Playback time in the source state after its speed is applied.
/// </param>
/// <param name="destinationState">
/// The destination of the active transition, or an empty ID between transitions.
/// </param>
/// <param name="transition">
/// The active transition ID, or an empty ID between transitions.
/// </param>
/// <param name="transitionProgress">
/// Normalized elapsed time of the current transition.
/// </param>
public readonly record struct AnimationControllerStatus(
    [property: SerializableProperty] Guid state,
    [property: SerializableProperty] double stateSeconds,
    [property: SerializableProperty] Guid destinationState,
    [property: SerializableProperty] Guid transition,
    [property: SerializableProperty] float transitionProgress
) {
    /// <summary>
    /// Gets the logical playback identity preserved by a successful checkpoint restore.
    /// A fresh playback of the same controller has a distinct identity.
    /// </summary>
    [SerializableProperty]
    public Guid playbackID { get; internal init; }
}
