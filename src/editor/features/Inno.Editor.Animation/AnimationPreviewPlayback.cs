using System;
using System.Diagnostics;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Core.Events;

namespace Inno.Editor.Animation;

/// <summary>
/// Owns sampling-only controller playback for an Editor preview surface.
/// </summary>
public sealed class AnimationPreviewPlayback : IDisposable
{
    private readonly AnimationAsset m_asset;
    private readonly AnimationRuntime m_runtime = new(new EventDispatcher(), SamplingSink.INSTANCE, maxPlaybacks: 1);
    private AnimationPlaybackHandle m_handle;
    private long m_timestamp;

    /// <summary>
    /// Creates an inactive preview for a document or one motion from that document.
    /// </summary>
    /// <param name="asset">
    /// The detached draft used on the Editor owner thread.
    /// </param>
    /// <param name="motion">
    /// The optional standalone motion to preview.
    /// </param>
    public AnimationPreviewPlayback(
        AnimationAsset asset,
        AnimationMotion? motion = null
    ) {
        ArgumentNullException.ThrowIfNull(asset);
        m_asset = motion is null ? asset : CreatePreviewAsset(motion.id, 1f, [motion], [], []);
    }

    /// <summary>
    /// Gets whether the preview currently advances.
    /// </summary>
    public bool isPlaying => m_timestamp != 0;

    /// <summary>
    /// Gets the current state and transition, or the default status when stopped.
    /// </summary>
    public AnimationControllerStatus status
        => m_runtime.TryGetControllerStatus(m_handle, out AnimationControllerStatus value) ? value : default;

    /// <summary>
    /// Starts a new sampling-only instance from the preview definition.
    /// </summary>
    public void Play()
    {
        Stop();
        m_handle = m_runtime.Play(m_asset, AnimationTarget.samplingOnly);
        m_timestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Retires the current preview instance.
    /// </summary>
    public void Stop()
    {
        _ = m_runtime.Stop(m_handle);
        m_handle = default;
        m_timestamp = 0;
    }

    /// <summary>
    /// Advances the active instance by the elapsed Editor preview time.
    /// </summary>
    public void Advance()
    {
        if (isPlaying)
        {
            long now = Stopwatch.GetTimestamp();
            float seconds = (float)Stopwatch.GetElapsedTime(m_timestamp, now).TotalSeconds;
            m_runtime.Update(seconds, seconds);
            m_timestamp = now;
        }
    }

    /// <summary>
    /// Reads the preview's current interval for an extension track.
    /// </summary>
    /// <param name="binding">
    /// The stable ID of the track binding.
    /// </param>
    /// <returns>
    /// The borrowed interval, or an empty interval when the preview has no matching track.
    /// </returns>
    public AnimationExtensionSegment Sample(string binding)
        => m_runtime.TrySampleExtension(m_handle, binding, out AnimationExtensionSegment segment) ? segment : default;

    /// <summary>
    /// Applies a parameter value to the current preview instance.
    /// </summary>
    /// <param name="parameter">
    /// The authored identity and the preview value.
    /// </param>
    public void SetParameter(AnimationParameter parameter)
    {
        if (parameter.isFloat)
        {
            _ = m_runtime.SetFloat(m_handle, parameter.id, parameter.defaultFloat);
        }
        else if (parameter.isTrigger)
        {
            _ = m_runtime.Trigger(m_handle, parameter.id);
        }
        else
        {
            _ = m_runtime.SetBool(m_handle, parameter.id, parameter.defaultBool);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_runtime.Dispose();
        m_handle = default;
        m_timestamp = 0;
    }

    /// <summary>
    /// Creates an inactive preview for one blend tree using the same runtime that evaluates a controller.
    /// </summary>
    /// <param name="asset">
    /// The detached draft containing the blend tree's parameters and motions.
    /// </param>
    /// <param name="tree">
    /// The blend tree to preview.
    /// </param>
    /// <param name="speed">
    /// The speed of the preview's state.
    /// </param>
    /// <returns>
    /// An owner-thread preview disposed by the caller.
    /// </returns>
    public static AnimationPreviewPlayback ForBlendTree(
        AnimationAsset asset,
        AnimationBlendTree tree,
        float speed
    ) => new(CreatePreviewAsset(tree.id, speed, asset.motions, asset.parameters, [tree]));

    private static AnimationAsset CreatePreviewAsset(
        Guid motion,
        float speed,
        AnimationMotion[] motions,
        System.Collections.Generic.HashSet<AnimationParameter> parameters,
        AnimationBlendTree[] trees
    ) {
        var state = new AnimationState { motionID = motion, speed = speed };
        return new AnimationAsset
        {
            states = [state],
            defaultState = state.id,
            parameters = parameters,
            motions = motions,
            blendTrees = trees
        };
    }

    private sealed class SamplingSink : IAnimationBindingSink
    {
        internal static readonly SamplingSink INSTANCE = new();

        void IAnimationBindingSink.Apply(ReadOnlySpan<AnimationSample> samples) {}
    }
}
