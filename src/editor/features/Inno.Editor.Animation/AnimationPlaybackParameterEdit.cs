using System;
using Inno.Animation;

namespace Inno.Editor.Animation;

/// <summary>
/// Requests a typed parameter edit on an exact controller instance in the current Play session.
/// </summary>
/// <param name="assetID">
/// Persistent identity of the controller asset.
/// </param>
/// <param name="playbackID">
/// Logical identity of the observed playback. A restarted controller has a different identity and rejects the edit.
/// </param>
/// <param name="parameter">
/// The authored parameter identity, type, and desired value.
/// </param>
public readonly record struct AnimationPlaybackParameterEdit(
    Guid assetID,
    Guid playbackID,
    AnimationParameter parameter
);
