using System;

namespace Inno.Animation.Runtime;

/// <summary>
/// Configures session playback capacity and property bindings.
/// </summary>
/// <param name="maxPlaybacks">
/// Positive playback capacity.
/// </param>
/// <param name="applyUnclaimed">
/// Applies a sample that has no registered provider in this session.
/// </param>
public sealed record AnimationRuntimeOptions(
    int maxPlaybacks = 16_384,
    Func<AnimationSample, bool>? applyUnclaimed = null
);
