using System;
using System.Collections.Generic;
using System.IO;
using Inno.Core.Serialization;

namespace Inno.Animation.Runtime;

public sealed partial class AnimationRuntime
{
    /// <summary>
    /// Gets the logical playback identity for a live generation-local handle.
    /// </summary>
    /// <param name="handle">
    /// The handle issued by this runtime.
    /// </param>
    /// <returns>
    /// The identity carried through a checkpoint, or an empty identity for a retired handle.
    /// </returns>
    public Guid GetPlaybackID(AnimationPlaybackHandle handle)
        => TryGetPlayback(handle, out Playback? playback) ? playback.playbackID : Guid.Empty;

    /// <summary>
    /// Resolves a logical playback to its current handle on the session owner thread.
    /// </summary>
    /// <param name="playbackID">
    /// The logical playback identity captured before handoff.
    /// </param>
    /// <param name="handle">
    /// The current handle, or the default value if the playback has retired.
    /// </param>
    /// <returns>
    /// True only for an active slot with the supplied identity.
    /// </returns>
    public bool TryResolvePlayback(
        Guid playbackID,
        out AnimationPlaybackHandle handle
    ) {
        for (int index = 0; index < m_playbacks.Count; index++)
        {
            if (m_playbacks[index] is { } playback && playback.playbackID == playbackID)
            {
                handle = m_handles.Create(index, playback.generation);
                return true;
            }
        }
        handle = default;
        return false;
    }

    /// <summary>
    /// Captures live slots in sample order between frames on the session owner thread.
    /// </summary>
    /// <param name="serialization">
    /// The host registry for the current generation.
    /// </param>
    /// <param name="resolve">
    /// Resolves an exact persistent destination in this session, returning default when unavailable.
    /// </param>
    /// <param name="byteLimit">
    /// The maximum encoded length in bytes.
    /// </param>
    /// <returns>
    /// Detached playback bytes including frozen tracks and markers, or empty memory for an idle session.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The payload exceeds the budget or a destination no longer belongs to this session.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The session has retired.
    /// </exception>
    public ReadOnlyMemory<byte> CapturePlayback(
        SerializationRegistry serialization,
        Func<Guid, AnimationTarget> resolve,
        int byteLimit
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentOutOfRangeException.ThrowIfNegative(byteLimit);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (playbackCount == 0) return default;

        var slots = new AnimationSessionSnapshot.Slot[playbackCount];
        int index = 0;
        foreach (Playback? playback in m_playbacks)
        {
            if (playback is null) continue;

            AnimationTarget target = playback.target;
            if (!target.isSamplingOnly && !target.Equals(resolve(target.persistentID)))
            {
                throw new InvalidDataException($"Animation destination '{target.persistentID}' has retired.");
            }
            slots[index++] = new AnimationSessionSnapshot.Slot
            {
                playbackID = playback.playbackID,
                targetID = target.persistentID,
                isSamplingOnly = target.isSamplingOnly,
                options = playback.options,
                state = playback.state,
                time = playback.time,
                duration = playback.clip.duration,
                tracks = playback.clip.tracks,
                events = playback.clip.events
            };
        }
        return serialization.CaptureSnapshot(new AnimationSessionSnapshot { slots = slots }).ToArray(byteLimit);
    }

    /// <summary>
    /// Replaces the prepared session's slots after destination resolution without sampling or dispatching markers.
    /// Call between frames on the owner thread. Successful replacement invalidates every previous handle.
    /// </summary>
    /// <param name="serialization">
    /// The destination host registry.
    /// </param>
    /// <param name="resolve">
    /// Resolves each persistent destination in the prepared world, returning default when unavailable.
    /// </param>
    /// <param name="snapshot">
    /// The complete bounded payload from the source session, or empty memory to clear a previous preparation.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The checkpoint is inconsistent, a destination is unavailable or the session lacks capacity.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The session has retired.
    /// </exception>
    public void RestorePlayback(
        SerializationRegistry serialization,
        Func<Guid, AnimationTarget> resolve,
        ReadOnlyMemory<byte> snapshot
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(resolve);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (snapshot.IsEmpty && playbackCount == 0) return;

        AnimationSessionSnapshot.Slot[] slots = snapshot.IsEmpty
                                                ? []
                                                : serialization.Deserialize<AnimationSessionSnapshot>(snapshot.Span).slots;
        if (slots is null || slots.Length > m_maxPlaybacks || !snapshot.IsEmpty && slots.Length == 0)
        {
            throw new InvalidDataException("The animation checkpoint has an invalid slot count.");
        }

        var replacements = new Playback[slots.Length];
        HashSet<Guid> identities = [];
        for (int index = 0; index < slots.Length; index++)
        {
            AnimationSessionSnapshot.Slot slot = slots[index];
            if (slot.playbackID == Guid.Empty || !identities.Add(slot.playbackID)
                || slot.isSamplingOnly != (slot.targetID == Guid.Empty)
                || !Enum.IsDefined(slot.state) || !float.IsFinite(slot.time) || slot.time < 0f || slot.time > slot.duration
            ) {
                throw new InvalidDataException($"Animation slot '{slot.playbackID}' has invalid playback state.");
            }
            AnimationTarget target = slot.isSamplingOnly ? AnimationTarget.samplingOnly : resolve(slot.targetID);
            if (!target.isValid || target.persistentID != slot.targetID)
            {
                throw new InvalidDataException($"Animation destination '{slot.targetID}' is unavailable.");
            }

            ValidateOptions(slot.options);
            var clip = new AnimationClipAsset { duration = slot.duration, tracks = slot.tracks, events = slot.events };
            clip.Validate();
            replacements[index] = new Playback(AnimationClipSnapshot.Capture(clip), target, slot.options, 1, slot.playbackID)
            {
                state = slot.state,
                time = slot.time
            };
        }

        // A preparation refresh can reuse this runtime, so retire its handle domain before reusing slot numbers.
        m_playbacks.EnsureCapacity(replacements.Length);
        m_slotGenerations.EnsureCapacity(replacements.Length);
        m_handles = new AnimationPlaybackAllocator();
        m_freeSlots.Clear();
        m_slotGenerations.Clear();
        m_playbacks.Clear();
        foreach (Playback playback in replacements)
        {
            m_slotGenerations.Add(playback.generation);
            m_playbacks.Add(playback);
        }
    }
}
