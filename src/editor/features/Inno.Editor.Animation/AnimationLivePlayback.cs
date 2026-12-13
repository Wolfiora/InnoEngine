using System;
using System.Collections.Generic;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

/// <summary>
/// Holds one detached observation of a controller playback in the active Play session.
/// </summary>
/// <remarks>
/// The observation never borrows the Play generation. Parameter edits go through the
/// <c>animation/set-playback-parameter</c> action, which addresses the exact logical playback,
/// so the setters of this observation always reject.
/// </remarks>
public sealed class AnimationLivePlayback : IAnimationPlaybackParameters
{
    private readonly AnimationParameter[] m_parameters;
    private readonly AnimationPlaybackSnapshot m_controller;
    private readonly AnimationAsset? m_definition;
    private AnimationControllerPlayback? m_sampler;
    private bool m_samplerResolved;

    internal AnimationLivePlayback(
        AnimationControllerInspection inspection,
        EditorObjectReference target,
        AnimationAsset? definition
    ) {
        m_parameters = inspection.parameters ?? [];
        m_controller = inspection.controller;
        m_definition = definition;
        this.assetID = inspection.assetID;
        this.playbackID = inspection.playbackID;
        this.playbackStatus = inspection.status;
        this.isPaused = inspection.isPaused;
        this.target = target;
    }

    /// <summary>
    /// Gets the persistent identity of the controller asset.
    /// </summary>
    public Guid assetID { get; }

    /// <summary>
    /// Gets the logical playback identity preserved across Play worker generations.
    /// </summary>
    public Guid playbackID { get; }

    /// <summary>
    /// Gets the live object receiving this animation.
    /// </summary>
    public EditorObjectReference target { get; }

    /// <summary>
    /// Gets the state and transition observed by this operation.
    /// </summary>
    public AnimationControllerStatus playbackStatus { get; }

    /// <summary>
    /// Gets whether the observed playback was paused.
    /// </summary>
    public bool isPaused { get; }

    /// <summary>
    /// Gets the parameter definitions captured by this playback with their observed values in the default fields.
    /// </summary>
    public IReadOnlyList<AnimationParameter> parameters => m_parameters;

    /// <summary>
    /// Samples a provider-owned interval for the observed state against the canonical controller definition.
    /// </summary>
    /// <param name="bindingID">
    /// Stable ID of the extension binding.
    /// </param>
    /// <param name="segment">
    /// Receives the selected interval.
    /// </param>
    /// <returns>
    /// True when the canonical definition still matches the observed playback and supplies the binding.
    /// </returns>
    public bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        if (!m_samplerResolved)
        {
            m_samplerResolved = true;
            if (m_definition is { isMissing: false } definition)
            {
                var sampler = new AnimationControllerPlayback(definition);
                m_sampler = sampler.TryRestore(m_controller) ? sampler : null;
            }
        }
        segment = default;
        return m_sampler?.TrySampleExtensionSegment(bindingID, out segment) == true;
    }

    /// <inheritdoc/>
    public bool TryGetBool(
        Guid parameter,
        out bool value
    ) {
        int index = Array.FindIndex(m_parameters, item => item.id == parameter && !item.isFloat && !item.isTrigger);
        value = index >= 0 && m_parameters[index].defaultBool;
        return index >= 0;
    }

    /// <inheritdoc/>
    public bool TryGetFloat(
        Guid parameter,
        out float value
    ) {
        int index = Array.FindIndex(m_parameters, item => item.id == parameter && item.isFloat);
        value = index >= 0 ? m_parameters[index].defaultFloat : 0f;
        return index >= 0;
    }

    bool IAnimationPlaybackParameters.SetBool(
        Guid parameter,
        bool value
    ) => false;

    bool IAnimationPlaybackParameters.SetFloat(
        Guid parameter,
        float value
    ) => false;
}
