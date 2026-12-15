using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// A detached read of controller playback. Unlike a checkpoint, it cannot restore or advance playback.
/// </summary>
public struct AnimationPlaybackProjection
{
    [SerializableProperty]
    internal Guid controllerID { get; set; }

    [SerializableProperty]
    internal AnimationControllerStatus playbackStatus { get; set; }

    [SerializableProperty]
    internal AnimationParameter[] declarations { get; set; }

    [SerializableProperty]
    internal Dictionary<Guid, bool> flags { get; set; }

    [SerializableProperty]
    internal Dictionary<Guid, float> floats { get; set; }

    [SerializableProperty]
    internal Dictionary<string, AnimationExtensionSegment> tracks { get; set; }

    /// <summary>
    /// Gets the sampled controller asset identity.
    /// </summary>
    public Guid assetID => controllerID;

    /// <summary>
    /// Gets the playback status as sampled by the controller owner.
    /// </summary>
    public AnimationControllerStatus status => playbackStatus;

    /// <summary>
    /// Gets the sampled parameter declarations.
    /// </summary>
    public IReadOnlyList<AnimationParameter> parameters => Array.AsReadOnly(declarations ?? []);

    /// <summary>
    /// Reads a sampled Boolean input.
    /// </summary>
    /// <param name="id">
    /// The stable input identity.
    /// </param>
    /// <param name="value">
    /// Receives the sampled value, when present.
    /// </param>
    /// <returns>
    /// Whether the sample includes this Boolean input.
    /// </returns>
    public bool TryGetBool(
        Guid id,
        out bool value
    ) {
        value = false;
        return flags?.TryGetValue(id, out value) == true;
    }

    /// <summary>
    /// Reads a sampled floating-point input.
    /// </summary>
    /// <param name="id">
    /// The stable input identity.
    /// </param>
    /// <param name="value">
    /// Receives the sampled value, when present.
    /// </param>
    /// <returns>
    /// Whether the sample includes this floating-point input.
    /// </returns>
    public bool TryGetFloat(
        Guid id,
        out float value
    ) {
        value = 0f;
        return floats?.TryGetValue(id, out value) == true;
    }

    /// <summary>
    /// Copies the sampled extension interval for one binding.
    /// </summary>
    /// <param name="binding">
    /// The exact extension binding identity.
    /// </param>
    /// <returns>
    /// A caller-owned interval, or the default interval when the binding is unavailable.
    /// </returns>
    public AnimationExtensionSegment GetSegment(string binding)
    {
        if (tracks?.TryGetValue(binding, out AnimationExtensionSegment segment) != true)
        {
            return default;
        }
        return new(CopyKey(segment.left), CopyKey(segment.right), segment.progress);
    }

    internal static AnimationExtensionKey? CopyKey(AnimationExtensionKey? key)
        => key is null
           ? null
           : new AnimationExtensionKey()
           {
               id = key.id,
               frame = key.frame,
               value = key.value is { } value
                       ? new AnimationExtensionValue()
                       {
                           stableTypeID = value.stableTypeID,
                           data = (byte[])value.data.Clone(),
                           dependencies = (AssetDependency[])value.dependencies.Clone()
                       }
                       : null,
               outgoingTransitionID = key.outgoingTransitionID,
               outgoingCurve = key.outgoingCurve
           };
}
