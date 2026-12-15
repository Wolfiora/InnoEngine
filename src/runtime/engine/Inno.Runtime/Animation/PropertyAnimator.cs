using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;

namespace Inno.Runtime;

/// <summary>
/// Plays an animation controller's serialized property tracks on the owning object.
/// </summary>
[StableTypeID("a63fea47-1abc-43c7-89a9-76ab8872adbc")]
public sealed class PropertyAnimator : GameBehavior, IAnimationControllerPlayer, IAnimationPlaybackParameters
{
    private readonly HashSet<string> m_reportedProperties = new(StringComparer.Ordinal);
    private AnimationControllerPlayback? m_playback;
    private AnimationAsset? m_controller;
    private (string id, AnimationPropertyBinding binding)[] m_properties = [];

    /// <summary>
    /// Gets or assigns the controller, resetting playback to the default state.
    /// </summary>
    [SerializableProperty(order = 0)]
    public AnimationAsset? controller
    {
        get => m_controller;
        set
        {
            if (!ReferenceEquals(m_controller, value))
            {
                m_controller = value;
                m_playback = null;
                m_properties = [];
                m_reportedProperties.Clear();
            }
        }
    }

    /// <inheritdoc/>
    public AnimationControllerStatus playbackStatus => m_playback?.status ?? default;

    /// <summary>
    /// Gets a detached sample of the playback without advancing or initializing it.
    /// </summary>
    [ScriptingApiIgnore]
    [SerializableProperty(PropertyVisibility.RuntimeGet)]
    public AnimationPlaybackProjection? playbackProjection => m_playback?.CaptureProjection();

    /// <summary>
    /// Updates a Boolean input to the running controller.
    /// </summary>
    /// <param name="parameter">
    /// The stable identity of the Boolean parameter.
    /// </param>
    /// <param name="value">
    /// The new Boolean value.
    /// </param>
    /// <returns>
    /// Whether the controller accepted the value.
    /// </returns>
    public bool SetBool(
        Guid parameter,
        bool value
    ) => GetPlayback()?.SetBool(parameter, value) == true;

    /// <summary>
    /// Updates a floating-point input to the running controller.
    /// </summary>
    /// <param name="parameter">
    /// The stable identity of the floating-point parameter.
    /// </param>
    /// <param name="value">
    /// The new floating-point value.
    /// </param>
    /// <returns>
    /// Whether the controller accepted the value.
    /// </returns>
    public bool SetFloat(
        Guid parameter,
        float value
    ) => GetPlayback()?.SetFloat(parameter, value) == true;

    /// <inheritdoc/>
    public bool TryGetBool(
        Guid parameter,
        out bool value
    ) {
        value = false;
        return GetPlayback()?.TryGetBool(parameter, out value) == true;
    }

    /// <inheritdoc/>
    public bool TryGetFloat(
        Guid parameter,
        out float value
    ) {
        value = 0f;
        return GetPlayback()?.TryGetFloat(parameter, out value) == true;
    }

    /// <inheritdoc/>
    public bool TrySampleExtension(
        string bindingID,
        out AnimationExtensionKey? key
    ) {
        key = null;
        return m_playback?.TrySampleExtension(bindingID, out key) == true;
    }

    /// <inheritdoc/>
    public bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        segment = default;
        return m_playback?.TrySampleExtensionSegment(bindingID, out segment) == true;
    }

    /// <inheritdoc/>
    protected override void Update()
    {
        if (GetPlayback() is { } playback)
        {
            RuntimeSession session = RuntimeSession.current;
            playback.Advance(Time.deltaTime);
            foreach ((string id, AnimationPropertyBinding binding) in m_properties)
            {
                if (playback.TrySampleExtensionSegment(id, out AnimationExtensionSegment segment))
                {
                    try
                    {
                        session.ApplyAnimationProperty(gameObject, binding, segment);
                        m_reportedProperties.Remove(id);
                    }
                    catch (Exception error) when (RetirementPendingException.Find(error) is null)
                    {
                        if (m_reportedProperties.Add(id))
                        {
                            session.ReportAnimationPropertyFailure(id, error);
                        }
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void Reset()
    {
        controller = null;
        base.Reset();
    }

    [SerializableProperty(PropertyVisibility.Hide, order = 1)]
    private AnimationPlaybackSnapshot? playback
    {
        get => m_playback?.Capture();
        set
        {
            if (value is null)
            {
                m_playback = null;
            }
            else if (GetPlayback()?.TryRestore(value.Value) != true)
            {
                throw new InvalidOperationException("The Animation controller cannot restore the captured playback state.");
            }
        }
    }

    private AnimationControllerPlayback? GetPlayback()
    {
        if (m_controller is not { isMissing: false } asset)
        {
            return null;
        }
        if (m_playback is null)
        {
            m_playback = new AnimationControllerPlayback(asset);
            List<(string, AnimationPropertyBinding)> bindings = [];
            foreach (string id in asset.motions.SelectMany(motion => motion.extensionTracks)
                .Select(track => track.bindingId)
                .Distinct(StringComparer.Ordinal)
            ) {
                if (AnimationPropertyBinding.TryParse(id, out AnimationPropertyBinding binding))
                {
                    bindings.Add((id, binding));
                }
            }
            m_properties = bindings.ToArray();
        }
        return m_playback;
    }
}
