using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Runtime.Contracts;

namespace Inno.Animation.Runtime;

/// <summary>
/// Owns animation playback, sampling, blending, and marker dispatch for one runtime session.
/// </summary>
[RuntimeSubsystem("inno.runtime.animation", order = 400, dependencies = ["inno.runtime.scene"])]
public sealed partial class AnimationRuntime : RuntimeSubsystem, IAnimationService
{
    private const int MAX_MARKER_CYCLES_PER_UPDATE = 64;

    private readonly AnimationExecutionContext m_animationExecutionContext = new();
    private readonly AnimationSampling m_animationSampling = new();
    private readonly List<Playback?> m_playbacks = [];
    private readonly List<uint> m_slotGenerations = [];
    private readonly Stack<int> m_freeSlots = [];
    private readonly IAnimationBindingSink m_bindings;
    private readonly EventDispatcher? m_events;
    private readonly int m_maxPlaybacks;
    private AnimationPlaybackAllocator m_handles = new();
    private bool m_disposed;
    private long m_rejectedPlaybacks;
    private long m_bindingVersion;
    private IDiagnosticReporter? m_reloadDiagnostics;

    /// <summary>
    /// Creates one isolated animation runtime generation.
    /// </summary>
    /// <param name="events">
    /// Session event dispatcher that receives marker events, or null for a preview that produces no events.
    /// </param>
    /// <param name="bindings">
    /// Required output boundary; sampling-only playback must use an explicit sampling target.
    /// </param>
    /// <param name="maxPlaybacks">
    /// Positive active playback capacity; rejection occurs before allocating a handle.
    /// </param>
    public AnimationRuntime(
        EventDispatcher? events,
        IAnimationBindingSink bindings,
        int maxPlaybacks = 16_384
    ) {
        ArgumentNullException.ThrowIfNull(bindings);
        m_events = events;
        m_bindings = bindings;
        m_bindingVersion = (bindings as AnimationBindingRuntime)?.version ?? 0L;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPlaybacks);
        m_maxPlaybacks = maxPlaybacks;
    }

    /// <summary>
    /// Gets active animation playback slots.
    /// </summary>
    public int playbackCount => m_playbacks.Count - m_freeSlots.Count;

    /// <summary>
    /// Gets playback admissions rejected by finite capacity.
    /// </summary>
    public long rejectedPlaybacks => m_rejectedPlaybacks;

    /// <summary>
    /// Starts one clip with the runtime's default playback policy.
    /// </summary>
    /// <param name="clip">
    /// Valid clip to sample until completion or explicit stop.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <returns>
    /// A generation-checked handle owned by this runtime.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this runtime has been disposed.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="clip"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the clip is structurally invalid.
    /// </exception>
    public AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target
    ) => Play(clip, target, AnimationPlayOptions.defaultValue);

    /// <inheritdoc/>
    public AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target
    ) => Play(controller, target, AnimationPlayOptions.defaultValue);

    /// <summary>
    /// Starts one clip with an explicit clock, looping, speed, layer, and blend policy.
    /// </summary>
    /// <param name="clip">
    /// Valid clip to sample until completion or explicit stop.
    /// </param>
    /// <param name="target">
    /// The weak destination or explicit sampling-only policy.
    /// </param>
    /// <param name="options">
    /// Playback options validated before a runtime slot is allocated.
    /// </param>
    /// <returns>
    /// A generation-checked handle owned by this runtime.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this runtime has been disposed.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="clip"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="options"/> contains a non-finite or unsupported value.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the clip is structurally invalid.
    /// </exception>
    public AnimationPlaybackHandle Play(
        AnimationClipAsset clip,
        AnimationTarget target,
        AnimationPlayOptions options
    ) {
        ArgumentNullException.ThrowIfNull(clip);
        ValidateAdmission(target, options);
        clip.Validate();
        AnimationClipSnapshot snapshot = AnimationClipSnapshot.Capture(clip);
        return Admit(new Playback(target, options, Guid.NewGuid()) { clip = snapshot });
    }

    /// <inheritdoc/>
    public AnimationPlaybackHandle Play(
        AnimationAsset controller,
        AnimationTarget target,
        AnimationPlayOptions options
    ) {
        ArgumentNullException.ThrowIfNull(controller);
        ValidateAdmission(target, options);
        if (controller.isMissing)
        {
            throw new InvalidOperationException("A missing animation controller cannot be played.");
        }
        controller.Validate();
        AnimationAsset snapshot = AnimationControllerSnapshot.Capture(controller);
        var playback = new AnimationControllerPlayback(snapshot);
        return Admit(CreateControllerPlayback(playback, snapshot, controller.identity.persistentID, target, options));
    }

    private static Playback CreateControllerPlayback(
        AnimationControllerPlayback controller,
        AnimationAsset snapshot,
        Guid assetID,
        AnimationTarget target,
        AnimationPlayOptions options
    ) => new(target, options, controller.status.playbackID)
        {
            controller = controller,
            assetID = assetID,
            definition = snapshot,
            parameters = snapshot.parameters.ToArray(),
            controllerBindings = snapshot.motions
                .SelectMany(static motion => motion.tracks)
                .Select(static track => new AnimationBindingID(track.bindingId))
                .Distinct()
                .ToArray(),
            extensionBindings = snapshot.motions
                .SelectMany(static motion => motion.extensionTracks)
                .Select(static track => new AnimationBindingID(track.bindingId))
                .Distinct()
                .ToArray()
        };

    /// <summary>
    /// Finds the unique controller instance playing an asset on an exact destination.
    /// </summary>
    /// <param name="target">
    /// The current runtime destination.
    /// </param>
    /// <param name="assetID">
    /// Persistent identity of the authored asset.
    /// </param>
    /// <param name="handle">
    /// Receives the matching generation-checked handle.
    /// </param>
    /// <returns>
    /// True for a unique live match. Multiple instances require explicit selection by handle.
    /// </returns>
    public bool TryFindController(
        AnimationTarget target,
        Guid assetID,
        out AnimationPlaybackHandle handle
    ) {
        handle = default;
        if (m_disposed || assetID == Guid.Empty || target.isSamplingOnly || !target.isValid)
        {
            return false;
        }
        RefreshBindingGeneration();
        for (int slot = 0; slot < m_playbacks.Count; slot++)
        {
            if (m_playbacks[slot] is not { controller: not null } playback
                || playback.assetID != assetID || !playback.target.Equals(target)
            ) {
                continue;
            }
            if (handle.isValid)
            {
                handle = default;
                return false;
            }
            handle = m_handles.Create(slot, playback.generation);
        }
        return handle.isValid;
    }

    /// <summary>
    /// Reads the selected provider-owned key interval for a controller binding.
    /// </summary>
    /// <param name="handle">
    /// The live controller instance.
    /// </param>
    /// <param name="bindingID">
    /// The stable ID of the extension track to read.
    /// </param>
    /// <param name="segment">
    /// Receives the interval, borrowed for the current operation.
    /// </param>
    /// <returns>
    /// True when the active controller supplies this binding.
    /// </returns>
    public bool TrySampleExtension(
        AnimationPlaybackHandle handle,
        string bindingID,
        out AnimationExtensionSegment segment
    ) {
        segment = default;
        return GetController(handle)?.TrySampleExtensionSegment(bindingID, out segment) == true;
    }

    /// <summary>
    /// Copies the parameter definitions used when a controller was admitted.
    /// </summary>
    /// <param name="handle">
    /// The live controller instance.
    /// </param>
    /// <returns>
    /// Detached parameter definitions, or an empty array for an unavailable controller.
    /// </returns>
    public AnimationParameter[] GetControllerParameters(AnimationPlaybackHandle handle)
        => TryGetPlayback(handle, out Playback? playback) ? playback.parameters.ToArray() : [];

    /// <inheritdoc/>
    public bool TryGetControllerStatus(
        AnimationPlaybackHandle handle,
        out AnimationControllerStatus status
    ) {
        AnimationControllerPlayback? controller = GetController(handle);
        status = controller?.status ?? default;
        return controller is not null;
    }

    /// <inheritdoc/>
    public bool TryGetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out bool value
    ) {
        value = false;
        return GetController(handle)?.TryGetBool(parameterID, out value) == true;
    }

    /// <inheritdoc/>
    public bool TryGetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        out float value
    ) {
        value = 0f;
        return GetController(handle)?.TryGetFloat(parameterID, out value) == true;
    }

    /// <inheritdoc/>
    public bool SetBool(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        bool value
    ) => GetController(handle)?.SetBool(parameterID, value) == true;

    /// <inheritdoc/>
    public bool SetFloat(
        AnimationPlaybackHandle handle,
        Guid parameterID,
        float value
    ) => GetController(handle)?.SetFloat(parameterID, value) == true;

    /// <inheritdoc/>
    public bool Trigger(
        AnimationPlaybackHandle handle,
        Guid parameterID
    ) => GetController(handle)?.Trigger(parameterID) == true;

    /// <summary>
    /// Stops and retires one live playback slot.
    /// </summary>
    /// <param name="handle">
    /// Playback handle produced by this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live playback was retired; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Stop(AnimationPlaybackHandle handle)
    {
        if (!TryGetPlayback(handle, out Playback? playback))
        {
            return false;
        }
        (int slot, uint generation) identity = m_handles.Decode(handle);
        Retire(identity.slot, playback);
        return true;
    }

    /// <summary>
    /// Pauses one live playback without changing its clip-local time.
    /// </summary>
    /// <param name="handle">
    /// Playback handle produced by this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a playing playback became paused; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Pause(AnimationPlaybackHandle handle)
    {
        if (!TryGetPlayback(handle, out Playback? playback) || playback.state == AnimationPlaybackState.Paused)
        {
            return false;
        }
        playback.state = AnimationPlaybackState.Paused;
        return true;
    }

    /// <summary>
    /// Resumes one paused playback from its current clip-local time.
    /// </summary>
    /// <param name="handle">
    /// Playback handle produced by this runtime generation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a paused playback resumed; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Resume(AnimationPlaybackHandle handle)
    {
        if (!TryGetPlayback(handle, out Playback? playback) || playback.state == AnimationPlaybackState.Playing)
        {
            return false;
        }
        playback.state = AnimationPlaybackState.Playing;
        return true;
    }

    /// <summary>
    /// Seeks one live playback to a clamped clip-local time.
    /// </summary>
    /// <param name="handle">
    /// Playback handle produced by this runtime generation.
    /// </param>
    /// <param name="time">
    /// Finite clip-local time in seconds.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle was live and its time was updated; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="time"/> is not finite.
    /// </exception>
    public bool Seek(
        AnimationPlaybackHandle handle,
        float time
    ) {
        if (!float.IsFinite(time))
        {
            throw new ArgumentOutOfRangeException(nameof(time));
        }
        if (!TryGetPlayback(handle, out Playback? playback))
        {
            return false;
        }
        if (playback.controller is { } controller)
        {
            return controller.Seek(time);
        }
        playback.time = Math.Clamp(time, 0f, playback.clip!.duration);
        return true;
    }

    /// <summary>
    /// Tries to read the state and clip-local time of one live playback.
    /// </summary>
    /// <param name="handle">
    /// Playback handle produced by this runtime generation.
    /// </param>
    /// <param name="state">
    /// Receives the live playback state, or the default value when the handle is stale.
    /// </param>
    /// <param name="time">
    /// Receives clip-local time in seconds, using the dominant motion for a controller, or zero when the handle is stale.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the handle identifies a live playback; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetState(
        AnimationPlaybackHandle handle,
        out AnimationPlaybackState state,
        out float time
    ) {
        if (TryGetPlayback(handle, out Playback? playback))
        {
            state = playback.state;
            time = (float)(playback.controller?.motionSeconds ?? playback.time);
            return true;
        }
        state = default;
        time = 0f;
        return false;
    }

    /// <summary>
    /// Advances every playback and applies one deterministic blended sample batch.
    /// </summary>
    /// <param name="scaledDeltaTime">
    /// Non-negative scaled frame interval.
    /// </param>
    /// <param name="unscaledDeltaTime">
    /// Non-negative unscaled frame interval.
    /// </param>
    public void Update(
        float scaledDeltaTime,
        float unscaledDeltaTime
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!float.IsFinite(scaledDeltaTime) || scaledDeltaTime < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(scaledDeltaTime));
        }
        if (!float.IsFinite(unscaledDeltaTime) || unscaledDeltaTime < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(unscaledDeltaTime));
        }
        RefreshBindingGeneration();

        var samples = new Dictionary<(AnimationTarget target, AnimationBindingID binding), BlendAccumulator>();
        var extensions = new Dictionary<(AnimationTarget target, AnimationBindingID binding), ExtensionSelection>();
        for (int slot = 0; slot < m_playbacks.Count; slot++)
        {
            Playback? playback = m_playbacks[slot];
            if (playback is null)
            {
                continue;
            }
            AnimationPlaybackHandle handle = m_handles.Create(slot, playback.generation);
            if (playback.state == AnimationPlaybackState.Playing)
            {
                float delta = playback.options.clock == AnimationClock.Scaled
                              ? scaledDeltaTime
                              : unscaledDeltaTime;
                bool completed = Advance(handle, playback, (double)delta * playback.options.speed);
                Sample(playback, samples, extensions);
                if (completed)
                {
                    Retire(slot, playback);
                }
                continue;
            }
            Sample(playback, samples, extensions);
        }

        foreach (var (destination, extension) in extensions)
        {
            if (samples.TryGetValue(destination, out BlendAccumulator numeric) && numeric.layer <= extension.layer)
            {
                samples.Remove(destination);
            }
        }
        AnimationSample[] output = samples
            .Select(static pair => new AnimationSample(pair.Key.target, pair.Key.binding, pair.Value.Complete()))
            .Concat(
                extensions.Where(pair => !samples.ContainsKey(pair.Key))
                    .Select(static pair => AnimationSample.FromExtension(pair.Key.target, pair.Key.binding, pair.Value.segment))
            )
            .OrderBy(static sample => sample.target.persistentID)
            .ThenBy(static sample => sample.binding.value, StringComparer.Ordinal)
            .ToArray();
        m_bindings.Apply(output);
    }

    /// <summary>
    /// Creates playback with the session-owned discovered binding catalog and an optional composition binding.
    /// </summary>
    /// <param name="owner">
    /// The receiving runtime subsystem context. Its resource scope owns the catalog and its diagnostics.
    /// </param>
    /// <param name="applyUnclaimed">
    /// Optional owner-thread binding for samples without a registered provider.
    /// </param>
    /// <returns>
    /// A runtime whose playback retires with the receiving session.
    /// </returns>
    public static AnimationRuntime Create(
        RuntimeSubsystemContext owner,
        Func<AnimationSample, bool>? applyUnclaimed = null
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        DiagnosticReporter diagnostics = owner.resources.Own(
            owner.diagnostics.CreateReporter(new DiagnosticSource($"inno.animation.bindings.{owner.identities.domainID}", "Animation"))
        );
        AnimationBindingRuntime bindings = owner.resources.Own(new AnimationBindingRuntime(owner.types, diagnostics, applyUnclaimed));
        return new AnimationRuntime(owner.events, bindings)
        {
            m_reloadDiagnostics = owner.resources.Own(
                owner.diagnostics.CreateReporter(new DiagnosticSource($"inno.animation.playback.{owner.identities.domainID}", "Animation"))
            )
        };
    }

    /// <summary>
    /// Binds playback and its type-catalog-driven output to the receiving runtime session.
    /// </summary>
    /// <returns>
    /// A binding whose playback, providers and diagnostics retire with the session.
    /// </returns>
    public static RuntimeSubsystemBinding CreateBinding()
        => RuntimeSubsystemBinding.For(static owner => Create(owner));

    /// <summary>
    /// Captures snapshots and binds service façades.
    /// </summary>
    /// <param name="frame">
    /// The variable frame timing.
    /// </param>
    protected override void OnBeginFrame(RuntimeFrame frame)
    {
        RefreshBindingGeneration();
        OwnFrameScope(m_animationExecutionContext.EnterScope(this));
    }

    /// <summary>
    /// Advances domain state on the variable clock.
    /// </summary>
    /// <param name="frame">
    /// The variable frame timing.
    /// </param>
    protected override void OnUpdate(RuntimeFrame frame) => Update(frame.deltaTime, frame.unscaledDeltaTime);

    /// <summary>
    /// Releases every live playback in this runtime generation.
    /// </summary>
    protected override void OnStop()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_playbacks.Clear();
        m_slotGenerations.Clear();
        m_freeSlots.Clear();
    }

    private void RefreshBindingGeneration()
    {
        if (m_bindings is not AnimationBindingRuntime bindings || bindings.version == m_bindingVersion)
        {
            return;
        }
        m_bindingVersion = bindings.version;
        int retired = 0;
        for (int slot = 0; slot < m_playbacks.Count; slot++)
        {
            if (m_playbacks[slot] is { controller: not null } playback)
            {
                Retire(slot, playback);
                retired++;
            }
        }
        if (retired > 0)
        {
            m_reloadDiagnostics?.Publish(
                new Diagnostic(
                    "animation.controller.generation-reset",
                    $"The new extension generation retired {retired} controller playback(s). Start new instances to use the new generation.",
                    DiagnosticSeverity.Info
                )
            );
        }
    }

    private bool Advance(
        AnimationPlaybackHandle handle,
        Playback playback,
        double delta
    ) {
        if (delta <= 0d)
        {
            return false;
        }
        if (playback.controller is { } controller)
        {
            if (m_events is not null)
            {
                EmitControllerMarkers(handle, controller, delta);
            }
            controller.Advance(delta);
            return false;
        }

        AnimationClipSnapshot clip = playback.clip!;
        double total = playback.time + delta;
        EmitMarkers(handle, clip.events, clip.duration, playback.time, total, playback.options.loop);
        playback.time = playback.options.loop ? total % clip.duration : Math.Min(total, clip.duration);
        return !playback.options.loop && total >= clip.duration;
    }

    private void EmitControllerMarkers(
        AnimationPlaybackHandle handle,
        AnimationControllerPlayback controller,
        double delta
    ) {
        double offset = 0d;
        while (offset < delta)
        {
            AnimationMotion? motion = controller.GetDominantMotion(
                offset,
                delta,
                out double start,
                out double end,
                out double coveredUntil
            );
            if (motion is not null)
            {
                // A marker at the end of a dominance window belongs to the motion that reached it.
                EmitMarkers(handle, motion.events, motion.duration, start, end, motion.loop);
            }
            offset = coveredUntil;
        }
    }

    private void EmitMarkers(
        AnimationPlaybackHandle handle,
        AnimationEventMarker[] markers,
        double duration,
        double start,
        double end,
        bool loop
    ) {
        if (m_events is null || markers.Length == 0 || end <= start)
        {
            return;
        }
        if (!loop)
        {
            EmitMarkerInterval(handle, markers, duration, start, Math.Min(end, duration));
            return;
        }

        double cursor = start % duration;
        double endCursor = end % duration;
        // Removing both local offsets leaves a whole number of authored durations.
        double wraps = Math.Round(((end - start) + (cursor - endCursor)) / duration);
        for (int cycle = 0; cycle < wraps && cycle < MAX_MARKER_CYCLES_PER_UPDATE; cycle++)
        {
            EmitMarkerInterval(handle, markers, duration, cursor, duration);
            EmitMarkerInterval(handle, markers, duration, -1d, 0d);
            cursor = 0d;
        }
        if (wraps < MAX_MARKER_CYCLES_PER_UPDATE)
        {
            EmitMarkerInterval(handle, markers, duration, cursor, endCursor);
        }
    }

    private void EmitMarkerInterval(
        AnimationPlaybackHandle handle,
        AnimationEventMarker[] markers,
        double duration,
        double startExclusive,
        double endInclusive
    ) {
        foreach (AnimationEventMarker marker in markers)
        {
            double time = Math.Min(marker.time, duration);
            if (time > startExclusive && time <= endInclusive)
            {
                m_events?.Enqueue(new AnimationMarkerEvent(handle, marker.eventId, marker.payload));
            }
        }
    }

    private AnimationControllerPlayback? GetController(AnimationPlaybackHandle handle)
        => TryGetPlayback(handle, out Playback? playback) ? playback.controller : null;

    private void ValidateAdmission(
        AnimationTarget target,
        AnimationPlayOptions options
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        RefreshBindingGeneration();
        if (!target.isValid)
        {
            throw new ArgumentException("An explicit animation destination is required.", nameof(target));
        }
        ValidateOptions(options);
        if (playbackCount >= m_maxPlaybacks)
        {
            m_rejectedPlaybacks++;
            throw new InvalidOperationException("Animation playback capacity has been reached.");
        }
    }

    private AnimationPlaybackHandle Admit(Playback playback)
    {
        int slot = m_freeSlots.Count > 0 ? m_freeSlots.Pop() : m_playbacks.Count;
        if (slot == m_playbacks.Count)
        {
            m_slotGenerations.Add(1);
            m_playbacks.Add(playback);
        }
        else
        {
            m_playbacks[slot] = playback;
        }
        playback.generation = m_slotGenerations[slot];
        return m_handles.Create(slot, playback.generation);
    }

    private bool TryGetPlayback(
        AnimationPlaybackHandle handle,
        [NotNullWhen(true)] out Playback? playback
    ) {
        playback = null;
        if (m_disposed || !handle.isValid || handle.runtimeGeneration != m_handles.generation)
        {
            return false;
        }
        RefreshBindingGeneration();
        (int slot, uint generation) identity = m_handles.Decode(handle);
        if (identity.slot < 0 || identity.slot >= m_playbacks.Count)
        {
            return false;
        }
        playback = m_playbacks[identity.slot];
        return playback is not null && playback.generation == identity.generation;
    }

    private void Retire(
        int slot,
        Playback playback
    ) {
        uint next = unchecked(playback.generation + 1);
        if (next == 0)
        {
            next = 1;
        }
        m_slotGenerations[slot] = next;
        m_playbacks[slot] = null;
        m_freeSlots.Push(slot);
    }

    private void Sample(
        Playback playback,
        Dictionary<(AnimationTarget target, AnimationBindingID binding), BlendAccumulator> samples,
        Dictionary<(AnimationTarget target, AnimationBindingID binding), ExtensionSelection> extensions
    ) {
        if (playback.options.weight <= 0f)
        {
            return;
        }
        if (playback.clip is { } clip)
        {
            foreach (AnimationTrack track in clip.tracks)
            {
                Accumulate(
                    playback,
                    new AnimationBindingID(track.bindingId),
                    m_animationSampling.SampleTrack(track, (float)playback.time),
                    samples
                );
            }
        }
        else if (playback.controller is { } controller)
        {
            foreach (AnimationBindingID binding in playback.controllerBindings)
            {
                if (controller.TrySampleValue(binding.value, out AnimationValue value))
                {
                    Accumulate(playback, binding, value, samples);
                }
            }
            foreach (AnimationBindingID binding in playback.extensionBindings)
            {
                if (!controller.TrySampleExtensionSegment(binding.value, out AnimationExtensionSegment segment) || segment.left is null)
                {
                    continue;
                }
                (AnimationTarget target, AnimationBindingID binding) destination = (playback.target, binding);
                int layer = playback.options.layer;
                float weight = playback.options.weight;
                if (!extensions.TryGetValue(destination, out ExtensionSelection current) || layer > current.layer
                    || (layer == current.layer && weight > current.weight)
                ) {
                    extensions[destination] = new ExtensionSelection(layer, weight, segment);
                }
            }
        }
    }

    private static void Accumulate(
        Playback playback,
        AnimationBindingID binding,
        AnimationValue value,
        IDictionary<(AnimationTarget target, AnimationBindingID binding), BlendAccumulator> samples
    ) {
        (AnimationTarget target, AnimationBindingID binding) destination = (playback.target, binding);
        if (!samples.TryGetValue(destination, out BlendAccumulator accumulator)
            || playback.options.layer > accumulator.layer
        ) {
            samples[destination] = new BlendAccumulator(playback.options.layer, value, playback.options.weight);
        }
        else if (playback.options.layer == accumulator.layer && value.kind == accumulator.kind)
        {
            accumulator.Add(value, playback.options.weight);
            samples[destination] = accumulator;
        }
    }

    private static void ValidateOptions(AnimationPlayOptions options)
    {
        if (!Enum.IsDefined(options.clock))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The animation clock is unsupported.");
        }
        if (!float.IsFinite(options.speed) || options.speed < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Animation speed must be finite and non-negative.");
        }
        if (!float.IsFinite(options.weight) || options.weight < 0f || options.weight > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Animation weight must be between zero and one.");
        }
        if (!Enum.IsDefined(options.clock))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Animation clock must be a supported session clock.");
        }
    }

    private sealed class Playback(
        AnimationTarget target,
        AnimationPlayOptions options,
        Guid playbackID
    ) {
        internal Guid playbackID { get; } = playbackID;

        internal AnimationClipSnapshot? clip { get; init; }

        internal AnimationControllerPlayback? controller { get; init; }

        internal Guid assetID { get; init; }

        internal AnimationAsset? definition { get; init; }

        internal AnimationParameter[] parameters { get; init; } = [];

        internal AnimationBindingID[] controllerBindings { get; init; } = [];

        internal AnimationBindingID[] extensionBindings { get; init; } = [];

        internal AnimationTarget target { get; } = target;

        internal AnimationPlayOptions options { get; } = options;

        internal uint generation { get; set; }

        internal AnimationPlaybackState state { get; set; } = AnimationPlaybackState.Playing;

        internal double time { get; set; }
    }

    private readonly record struct ExtensionSelection(
        int layer,
        float weight,
        AnimationExtensionSegment segment
    );

    private struct BlendAccumulator(
        int layer,
        AnimationValue value,
        float weight
    ) {
        private AnimationValue m_sum = Multiply(value, weight);
        private float m_weight = weight;

        internal int layer { get; } = layer;

        internal AnimationValueKind kind => m_sum.kind;

        internal void Add(
            AnimationValue value,
            float weight
        ) {
            m_sum = AnimationSampling.AddWeighted(m_sum, value, weight);
            m_weight += weight;
        }

        internal AnimationValue Complete() => AnimationSampling.CompleteWeighted(m_sum, 1f / m_weight);

        private static AnimationValue Multiply(
            AnimationValue value,
            float weight
        ) => new(value.kind, value.x * weight, value.y * weight, value.z * weight, value.w * weight);
    }
}
