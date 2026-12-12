using System;
using Inno.Animation;

namespace Inno.Editor.Animation;

/// <summary>
/// Requests a typed parameter edit on an exact controller instance in the current Play session.
/// </summary>
/// <param name="assetID">
/// Persistent identity of the controller asset.
/// </param>
/// <param name="generation">
/// Runtime generation from the observed playback.
/// </param>
/// <param name="playback">
/// Opaque identity of the observed playback within that generation.
/// </param>
/// <param name="parameter">
/// The authored parameter identity, type, and desired value.
/// </param>
public readonly record struct AnimationPlaybackParameterEdit(
    Guid assetID,
    uint generation,
    ulong playback,
    AnimationParameter parameter
);
