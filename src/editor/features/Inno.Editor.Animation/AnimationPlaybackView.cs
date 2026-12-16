using System;
using System.Collections.Generic;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Animation;

/// <summary>
/// Read-only, detached view of one controller playing on a worker object.
/// </summary>
public sealed class AnimationPlaybackView
{
    private readonly AnimationPlaybackProjection m_sample;

    internal AnimationPlaybackView(
        EditorObjectReference reference,
        AnimationPlaybackProjection sample
    ) {
        this.reference = reference;
        m_sample = sample;
        this.parameters = sample.parameters;
    }

    /// <summary>
    /// Gets the exact object reference in the sampled worker generation.
    /// </summary>
    public EditorObjectReference reference { get; }

    /// <summary>
    /// Gets the controller asset identity.
    /// </summary>
    public Guid assetID => m_sample.assetID;

    /// <summary>
    /// Gets the current projected graph state.
    /// </summary>
    public AnimationControllerStatus status => m_sample.status;

    /// <summary>
    /// Gets the input declarations used by the sample.
    /// </summary>
    public IReadOnlyList<AnimationParameter> parameters { get; }

    /// <summary>
    /// Samples a track at the captured playback clocks without advancing them.
    /// </summary>
    /// <param name="binding">
    /// The exact animation track binding.
    /// </param>
    /// <returns>
    /// The sampled segment, or the default segment when the track is unavailable.
    /// </returns>
    public AnimationExtensionSegment Sample(string binding) => m_sample.GetSegment(binding);

    /// <summary>
    /// Reads a Boolean parameter from the sample.
    /// </summary>
    /// <param name="id">
    /// The stable input identity.
    /// </param>
    /// <param name="value">
    /// Receives the sampled value.
    /// </param>
    /// <returns>
    /// Whether the sample contains the input.
    /// </returns>
    public bool TryGetBool(
        Guid id,
        out bool value
    ) => m_sample.TryGetBool(id, out value);

    /// <summary>
    /// Reads a floating-point parameter from the sample.
    /// </summary>
    /// <param name="id">
    /// The stable input identity.
    /// </param>
    /// <param name="value">
    /// Receives the sampled value.
    /// </param>
    /// <returns>
    /// Whether the sample contains the input.
    /// </returns>
    public bool TryGetFloat(
        Guid id,
        out float value
    ) => m_sample.TryGetFloat(id, out value);

    /// <summary>
    /// Captures the exact playback and observed value for the shared input action.
    /// </summary>
    /// <param name="parameter">
    /// The input declaration with its proposed value.
    /// </param>
    /// <returns>
    /// The detached action argument, or null when the input is unavailable.
    /// </returns>
    public AnimationPlaybackParameterEdit? CreateEdit(AnimationParameter parameter)
    {
        float before;
        if (parameter.isFloat)
        {
            if (!TryGetFloat(parameter.id, out before))
            {
                return null;
            }
        }
        else
        {
            if (!TryGetBool(parameter.id, out bool flag))
            {
                return null;
            }
            before = flag ? 1f : 0f;
        }
        return new()
        {
            controllerID = assetID,
            playbackID = status.playbackID,
            parameterID = parameter.id,
            isFloat = parameter.isFloat,
            before = before,
            after = parameter.isFloat ? parameter.defaultFloat : parameter.defaultBool ? 1f : 0f
        };
    }
}
