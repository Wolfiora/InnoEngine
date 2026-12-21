using System;
using System.Diagnostics;
using Inno.Animation;

namespace Inno.Editor.Animation;

/// <summary>
/// Owns sampling-only controller playback for an Editor preview surface.
/// </summary>
internal sealed class AnimationPreviewPlayback : IDisposable
{
    private readonly AnimationAsset m_asset;
    private AnimationControllerPlayback? m_playback;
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
    public AnimationControllerStatus status => m_playback?.status ?? default;

    /// <summary>
    /// Starts a new sampling-only instance from the preview definition.
    /// </summary>
    public void Play()
    {
        Stop();
        m_playback = new AnimationControllerPlayback(m_asset);
        m_timestamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Retires the current preview instance.
    /// </summary>
    public void Stop()
    {
        m_playback = null;
        m_timestamp = 0;
    }

    /// <summary>
    /// Advances the active instance by the elapsed Editor preview time.
    /// </summary>
    public void Advance()
    {
        if (m_playback is not null && isPlaying)
        {
            long now = Stopwatch.GetTimestamp();
            float seconds = (float)Stopwatch.GetElapsedTime(m_timestamp, now).TotalSeconds;
            m_playback.Advance(seconds);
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
        => m_playback?.TrySampleExtensionSegment(binding, out AnimationExtensionSegment segment) == true ? segment : default;

    /// <summary>
    /// Applies a parameter value to the current preview instance.
    /// </summary>
    /// <param name="parameter">
    /// The authored identity and the preview value.
    /// </param>
    /// <returns>
    /// Whether the active controller accepted this parameter.
    /// </returns>
    public bool SetParameter(AnimationParameter parameter)
    {
        if (parameter.isFloat)
        {
            return m_playback?.SetFloat(parameter.id, parameter.defaultFloat) == true;
        }
        else if (parameter.isTrigger)
        {
            return m_playback?.Trigger(parameter.id) == true;
        }
        else
        {
            return m_playback?.SetBool(parameter.id, parameter.defaultBool) == true;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => Stop();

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

    /// <summary>
    /// Gets the playback position in seconds.
    /// </summary>
    internal double seconds => m_playback?.motionSeconds ?? 0;

    internal bool Pause()
    {
        if (!isPlaying) return false;
        Advance();
        m_timestamp = 0;
        return true;
    }

    internal bool Resume()
    {
        if (isPlaying || m_playback is null) return false;
        m_timestamp = Stopwatch.GetTimestamp();
        return true;
    }

    internal bool Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || m_playback?.Seek(seconds) != true) return false;
        if (isPlaying) m_timestamp = Stopwatch.GetTimestamp();
        return true;
    }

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
}
