using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Animation;

/// <summary>
/// Holds one controller instance's transient state and evaluates one ordered transition per step.
/// </summary>
public sealed class AnimationControllerPlayback : IAnimationPlaybackParameters
{
    private readonly AnimationAsset m_controller;
    private readonly Dictionary<Guid, bool> m_parameters = new();
    private readonly Dictionary<Guid, float> m_floats = new();
    private Guid m_playbackID = Guid.NewGuid();
    private AnimationTransition m_transition;
    private double m_transitionElapsed;
    private double m_destinationElapsed;
    private double m_elapsed;

    /// <summary>
    /// Starts playback from the authored default state and parameter values.
    /// </summary>
    /// <param name="controller">
    /// The validated animation document for this playback instance.
    /// </param>
    public AnimationControllerPlayback(AnimationAsset controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        m_controller = controller;
        foreach (AnimationParameter parameter in controller.parameters)
        {
            if (parameter.id == Guid.Empty)
            {
                continue;
            }
            if (parameter.isFloat)
            {
                m_floats.TryAdd(parameter.id, float.IsFinite(parameter.defaultFloat) ? parameter.defaultFloat : 0f);
            }
            else
            {
                m_parameters.TryAdd(parameter.id, parameter.defaultBool);
            }
        }
        this.state = controller.TryGetState(controller.defaultState, out _) ? controller.defaultState : Guid.Empty;
    }

    /// <summary>
    /// Gets the active source state.
    /// </summary>
    public Guid state { get; private set; }

    /// <summary>
    /// Gets the current state and transition progress.
    /// </summary>
    public AnimationControllerStatus status
        => new(
            state,
            m_elapsed,
            m_transition.to,
            m_transition.id,
            m_transition.to == Guid.Empty ? 0f : (float)(m_transitionElapsed / m_transition.durationSeconds)
        ) { playbackID = m_playbackID };

    /// <summary>
    /// Samples the controller for display without advancing its playback clocks.
    /// </summary>
    /// <returns>
    /// The detached state, input values and active extension intervals.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationPlaybackProjection CaptureProjection()
    {
        var tracks = new Dictionary<string, AnimationExtensionSegment>(StringComparer.Ordinal);
        if (GetExtensionMotion(out double seconds) is { } motion)
        {
            foreach (AnimationExtensionTrack track in motion.extensionTracks)
            {
                if (motion.TrySampleExtensionSegment(track.bindingId, seconds, out AnimationExtensionSegment segment))
                {
                    var interval = new AnimationExtensionSegment(
                        AnimationPlaybackProjection.CopyKey(segment.left),
                        AnimationPlaybackProjection.CopyKey(segment.right),
                        segment.progress
                    );
                    tracks.Add(track.bindingId, interval);
                }
            }
        }
        return new()
        {
            controllerID = m_controller.identity.persistentID,
            playbackStatus = status,
            declarations = [.. m_controller.parameters],
            flags = new(m_parameters),
            floats = new(m_floats),
            tracks = tracks
        };
    }

    /// <summary>
    /// Copies the clocks and parameter values without advancing the controller.
    /// </summary>
    /// <returns>
    /// A serializable snapshot owned by the caller.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationPlaybackSnapshot Capture()
        => new()
    {
        playbackID = m_playbackID,
        controller = m_controller.identity.persistentID,
        state = state,
        elapsed = m_elapsed,
        transition = m_transition.id,
        destination = m_transition.to,
        transitionElapsed = m_transition.to == Guid.Empty ? 0d : m_transitionElapsed,
        destinationElapsed = m_transition.to == Guid.Empty ? 0d : m_destinationElapsed,
        flags = new(m_parameters),
        floats = new(m_floats)
    };

    /// <summary>
    /// Restores a compatible snapshot without evaluating transitions or sampling tracks.
    /// </summary>
    /// <param name="snapshot">
    /// The detached clocks and values captured for this controller.
    /// </param>
    /// <returns>
    /// False for inconsistent state or changed parameter contracts. Rejection preserves current playback.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryRestore(AnimationPlaybackSnapshot snapshot)
    {
        if (snapshot.playbackID == Guid.Empty || snapshot.controller != m_controller.identity.persistentID
            || (snapshot.state == Guid.Empty ? m_controller.states.Length != 0 : !m_controller.TryGetState(snapshot.state, out _))
            || !ValidTime(snapshot.elapsed) || !ValidTime(snapshot.transitionElapsed) || !ValidTime(snapshot.destinationElapsed)
            || snapshot.flags is null || snapshot.flags.Count != m_parameters.Count
            || snapshot.floats is null || snapshot.floats.Count != m_floats.Count
        ) {
            return false;
        }
        AnimationTransition transition = default;
        if (snapshot.transition != Guid.Empty)
        {
            transition = Array.Find(m_controller.transitions, item => item.id == snapshot.transition);
            if (transition.id == Guid.Empty || transition.to != snapshot.destination
                || transition.from != Guid.Empty && transition.from != snapshot.state
                || snapshot.transitionElapsed >= transition.durationSeconds
            ) {
                return false;
            }
        }
        else if (snapshot.destination != Guid.Empty || snapshot.transitionElapsed != 0d || snapshot.destinationElapsed != 0d)
        {
            return false;
        }
        foreach (Guid id in snapshot.flags.Keys)
        {
            if (!m_parameters.ContainsKey(id))
            {
                return false;
            }
        }
        foreach ((Guid id, float value) in snapshot.floats)
        {
            if (!m_floats.ContainsKey(id) || !float.IsFinite(value))
            {
                return false;
            }
        }
        foreach ((Guid id, bool value) in snapshot.flags)
        {
            m_parameters[id] = value;
        }
        foreach ((Guid id, float value) in snapshot.floats)
        {
            m_floats[id] = value;
        }
        m_playbackID = snapshot.playbackID;
        state = snapshot.state;
        m_elapsed = snapshot.elapsed;
        m_transition = transition;
        m_transitionElapsed = snapshot.transitionElapsed;
        m_destinationElapsed = snapshot.destinationElapsed;
        return true;

        static bool ValidTime(double seconds) => double.IsFinite(seconds) && seconds >= 0d;
    }

    /// <inheritdoc cref="IAnimationPlaybackParameters.TryGetBool"/>
    public bool TryGetBool(
        Guid parameter,
        out bool value
    ) => m_parameters.TryGetValue(parameter, out value);

    /// <inheritdoc cref="IAnimationPlaybackParameters.TryGetFloat"/>
    public bool TryGetFloat(
        Guid parameter,
        out float value
    ) => m_floats.TryGetValue(parameter, out value);

    /// <summary>
    /// Updates a Boolean playback parameter.
    /// </summary>
    /// <param name="parameter">
    /// The parameter identity in the document.
    /// </param>
    /// <param name="value">
    /// The new parameter value.
    /// </param>
    /// <returns>
    /// Whether a matching parameter accepted the value.
    /// </returns>
    public bool SetBool(
        Guid parameter,
        bool value
    ) {
        if (!m_parameters.ContainsKey(parameter))
        {
            return false;
        }
        m_parameters[parameter] = value;
        return true;
    }

    /// <summary>
    /// Updates a floating-point playback parameter.
    /// </summary>
    /// <param name="parameter">
    /// The parameter identity in the document.
    /// </param>
    /// <param name="value">
    /// The new parameter value.
    /// </param>
    /// <returns>
    /// Whether a matching parameter accepted the value.
    /// </returns>
    public bool SetFloat(
        Guid parameter,
        float value
    ) {
        if (!float.IsFinite(value) || !m_floats.ContainsKey(parameter))
        {
            return false;
        }
        m_floats[parameter] = value;
        return true;
    }

    /// <summary>
    /// Samples the held extension key from the dominant motion for the requested binding.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding ID of the extension track.
    /// </param>
    /// <param name="key">
    /// Receives the authored key or null when playback precedes its first key.
    /// </param>
    /// <returns>
    /// Whether the dominant motion has the requested binding.
    /// </returns>
    /// <remarks>
    /// At equal weights the destination wins during a transition, and the lower child wins in a blend tree.
    /// </remarks>
    public bool TrySampleExtension(
        string bindingID,
        out AnimationExtensionKey? key
    ) {
        bool found = TrySampleExtensionSegment(bindingID, out AnimationExtensionSegment segment);
        key = segment.left;
        return found;
    }

    /// <summary>
    /// Samples an extension interval inside the motion chosen by the controller's discrete motion policy.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding identity to sample.
    /// </param>
    /// <param name="segment">
    /// Receives the current motion's consecutive keys and progress.
    /// </param>
    /// <returns>
    /// Whether the selected motion has the requested extension binding.
    /// </returns>
    public bool TrySampleExtensionSegment(
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        if (GetExtensionMotion(out double seconds) is { } motion)
        {
            return motion.TrySampleExtensionSegment(bindingID, seconds, out segment);
        }
        segment = default;
        return false;
    }

    private AnimationMotion? GetExtensionMotion(out double seconds)
    {
        bool destination = m_transition.to != Guid.Empty && m_transitionElapsed >= m_transition.durationSeconds * 0.5d;
        if (m_controller.TryGetState(destination ? m_transition.to : state, out AnimationState current))
        {
            Motion blend = ResolveMotion(current);
            AnimationMotion? motion = blend.weight > 0.5f ? blend.upper : blend.lower;
            if (motion is not null)
            {
                double elapsed = destination ? m_destinationElapsed : m_elapsed;
                seconds = TimeAtPhase(motion, elapsed, blend.duration);
                return motion;
            }
        }
        seconds = 0d;
        return null;
    }

    /// <summary>
    /// Samples and blends a numeric binding across the active states and blend trees.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding ID of a numeric track.
    /// </param>
    /// <param name="value">
    /// Receives the blended value when at least one motion provides the binding.
    /// </param>
    /// <returns>
    /// Whether the active motions provided a compatible track value.
    /// </returns>
    public bool TrySampleValue(
        string bindingID,
        out AnimationValue value
    ) {
        value = default;
        float total = 0f;
        float progress = status.transitionProgress;
        if (!AccumulateState(state, m_elapsed, 1f - progress, bindingID, ref value, ref total)
            || !AccumulateState(m_transition.to, m_destinationElapsed, progress, bindingID, ref value, ref total)
            || total <= 0f
        ) {
            value = default;
            return false;
        }
        value = AnimationSampling.CompleteWeighted(value, 1f / total);
        return true;
    }

    /// <summary>
    /// Advances the state machine and evaluates at most one ordered transition.
    /// </summary>
    /// <param name="seconds">
    /// The finite, nonnegative elapsed time since the last update.
    /// </param>
    public void Advance(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }
        if (!m_controller.TryGetState(state, out AnimationState current))
        {
            return;
        }

        m_elapsed = AdvanceMotion(m_elapsed, seconds, current.speed);
        if (m_transition.to != Guid.Empty && m_controller.TryGetState(m_transition.to, out AnimationState destination))
        {
            m_transitionElapsed += seconds;
            m_destinationElapsed = AdvanceMotion(m_destinationElapsed, seconds, destination.speed);
            if (m_transitionElapsed >= m_transition.durationSeconds)
            {
                state = destination.id;
                m_elapsed = m_destinationElapsed;
                m_transition = default;
            }
            return;
        }
        m_transition = default;
        foreach (AnimationTransition transition in m_controller.transitions)
        {
            if ((transition.from != Guid.Empty && transition.from != state)
                || transition.to == state
                || !m_controller.TryGetState(transition.to, out _)
                || !ExitReached(transition, current)
                || !ConditionsMet(transition.conditions)
            ) {
                continue;
            }
            if (float.IsFinite(transition.durationSeconds) && transition.durationSeconds > 0)
            {
                m_transition = transition;
                m_transitionElapsed = 0d;
                m_destinationElapsed = 0d;
            }
            else
            {
                state = transition.to;
                m_elapsed = 0d;
            }
            return;
        }
    }

    private bool ExitReached(
        AnimationTransition transition,
        AnimationState current
    ) {
        if (!transition.hasExitTime)
        {
            return true;
        }
        double duration = ResolveMotion(current).duration;
        return duration > 0d && float.IsFinite(transition.exitTime)
               && m_elapsed >= duration * Math.Max(0f, transition.exitTime);
    }

    private Motion ResolveMotion(AnimationState current)
    {
        if (m_controller.TryGetMotion(current.motionID, out AnimationMotion? clip) && clip is not null)
        {
            return new Motion(clip, null, 0f, clip.duration);
        }
        AnimationBlendTree? tree = m_controller.FindBlendTree(current.motionID);
        if (tree is null || !m_floats.TryGetValue(tree.parameterID, out float value))
        {
            return default;
        }

        AnimationMotion? lower = null;
        AnimationMotion? upper = null;
        float low = float.NegativeInfinity;
        float high = float.PositiveInfinity;
        foreach (AnimationBlendChild child in tree.children)
        {
            if (!float.IsFinite(child.threshold) || !m_controller.TryGetMotion(child.motionID, out clip) || clip is null)
            {
                continue;
            }
            if (child.threshold <= value && child.threshold > low)
            {
                lower = clip;
                low = child.threshold;
            }
            if (child.threshold >= value && child.threshold < high)
            {
                upper = clip;
                high = child.threshold;
            }
        }
        if (lower is null || upper is null || low == high)
        {
            clip = lower ?? upper;
            return new Motion(clip, null, 0f, clip?.duration ?? 0d);
        }

        double weight = ((double)value - low) / ((double)high - low);
        double duration = lower.duration + (upper.duration - lower.duration) * weight;
        return new Motion(lower, upper, (float)weight, duration);
    }

    private bool AccumulateState(
        Guid stateID,
        double elapsed,
        float weight,
        string bindingID,
        ref AnimationValue value,
        ref float total
    ) {
        if (weight <= 0f || !m_controller.TryGetState(stateID, out AnimationState current))
        {
            return true;
        }
        Motion blend = ResolveMotion(current);
        return AccumulateTrack(blend.lower, elapsed, blend.duration, weight * (1f - blend.weight), bindingID, ref value, ref total)
               && AccumulateTrack(blend.upper, elapsed, blend.duration, weight * blend.weight, bindingID, ref value, ref total);
    }

    private bool ConditionsMet(AnimationCondition[]? conditions)
    {
        if (conditions is not null)
        {
            foreach (AnimationCondition condition in conditions)
            {
                if (!m_parameters.TryGetValue(condition.parameterID, out bool value) || value != condition.value)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool AccumulateTrack(
        AnimationMotion? motion,
        double elapsed,
        double duration,
        float weight,
        string bindingID,
        ref AnimationValue value,
        ref float total
    ) {
        if (motion is null || weight <= 0f
            || !motion.TrySampleValue(bindingID, TimeAtPhase(motion, elapsed, duration), out AnimationValue sample)
        ) {
            return true;
        }
        if (total > 0f && value.kind != sample.kind)
        {
            return false;
        }
        value = total > 0f
                ? AnimationSampling.AddWeighted(value, sample, weight)
                : new AnimationValue(sample.kind, sample.x * weight, sample.y * weight, sample.z * weight, sample.w * weight);
        total += weight;
        return true;
    }

    private static double TimeAtPhase(
        AnimationMotion motion,
        double elapsed,
        double duration
    ) => Math.Min(double.MaxValue, elapsed * (motion.duration / duration));

    private static double AdvanceMotion(
        double elapsed,
        double seconds,
        float speed
    ) {
        double rate = float.IsFinite(speed) ? Math.Max(0f, speed) : 0f;
        return Math.Min(double.MaxValue, elapsed + seconds * rate);
    }

    private readonly record struct Motion(
        AnimationMotion? lower,
        AnimationMotion? upper,
        float weight,
        double duration
    );
}
