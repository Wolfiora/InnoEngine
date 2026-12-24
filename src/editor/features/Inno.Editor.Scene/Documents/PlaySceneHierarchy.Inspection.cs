using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

internal sealed partial class PlaySceneHierarchy
{
    private const int INSPECTION_TARGET_LIMIT = 64;
    private static readonly TimeSpan RESAMPLE_INTERVAL = TimeSpan.FromMilliseconds(250);

    private readonly Dictionary<EditorObjectReference, InspectionInterest> m_inspections = [];
    private readonly HashSet<HistoryInspectionLease> m_historyInspections = [];
    private HashSet<EditorObjectReference> m_historyTargets = [];
    private (EditorObjectReference reference, InspectionInterest interest, Task<ScriptExecutionInspection?> read)? m_pendingInspection;
    private bool m_historyTargetsDirty;

    internal ulong inspectionVersion { get; private set; }

    internal IDisposable? ObserveInspection(EditorObjectReference reference)
    {
        Refresh();
        if (!m_targets.TryGetValue(reference, out SceneObjectSnapshot? target) || target.isMissing)
        {
            return null;
        }
        InspectionInterest? interest = m_inspections.GetValueOrDefault(reference);
        if ((interest is null || interest.consumers == 0)
            && m_inspections.Values.Count(static existing => existing.consumers != 0) >= INSPECTION_TARGET_LIMIT
        ) {
            return null;
        }
        if (interest is null)
        {
            m_inspections.Add(reference, interest = new InspectionInterest());
        }
        interest.consumers++;
        return new InspectionLease(this, reference, interest);
    }

    internal IDisposable ObserveHistoryProperties(PlaySceneHistoryData data)
    {
        var lease = new HistoryInspectionLease(
            this,
            data.sessionID,
            data.generation,
            data.properties.Select(static entry => (entry.targetID, entry.binding!)).Distinct().ToImmutableArray()
        );
        m_historyInspections.Add(lease);
        m_historyTargetsDirty = true;
        return lease;
    }

    internal IReadOnlyList<ScenePropertySnapshot> GetProperties(
        EditorObjectReference reference,
        int offset,
        int count
    ) {
        Refresh();
        if (!m_targets.ContainsKey(reference))
        {
            throw new ArgumentException("The exact target is not in the Play projection.", nameof(reference));
        }
        return m_inspections.GetValueOrDefault(reference)?.snapshot is { } snapshot
               ? Array.AsReadOnly(snapshot.Skip(offset).Take(count).ToArray())
               : [];
    }

    internal ScenePropertyProjectionState GetInspectionState(EditorObjectReference reference)
    {
        Refresh();
        if (!m_targets.TryGetValue(reference, out SceneObjectSnapshot? target))
        {
            return ScenePropertyProjectionState.Retired;
        }
        if (target.isMissing)
        {
            return ScenePropertyProjectionState.Unavailable;
        }
        return m_inspections.GetValueOrDefault(reference) switch
        {
            null => ScenePropertyProjectionState.NotRequested,
            { received: false } => ScenePropertyProjectionState.Pending,
            { snapshot: null } => ScenePropertyProjectionState.Unavailable,
            _ => ScenePropertyProjectionState.Ready
        };
    }

    internal void PublishPropertyValues(ImmutableArray<ScriptExecutionScenePropertyEdit> changes)
    {
        if (changes.IsDefaultOrEmpty)
        {
            return;
        }
        foreach (var group in changes.GroupBy(entry => Reference(entry.target)))
        {
            if (!m_inspections.TryGetValue(group.Key, out InspectionInterest? interest) || interest.snapshot is null)
            {
                continue;
            }
            // Keep the authoritative value visible while the next inspection resolves conditions and permissions.
            ScenePropertySnapshot[] rows = interest.snapshot.ToArray();
            foreach (ScriptExecutionScenePropertyEdit entry in group)
            {
                int index = Array.FindIndex(rows, row => row.inspection.name == entry.change.name);
                if (index < 0)
                {
                    continue;
                }
                ScenePropertySnapshot row = rows[index];
                rows[index] = new ScenePropertySnapshot(
                    row.target,
                    row.inspection,
                    row.contracts,
                    entry.change.json,
                    row.unavailableReason,
                    readOnlyReason: row.readOnlyReason,
                    requiresPausedPlay: true
                );
            }
            interest.snapshot = Array.AsReadOnly(rows);
            interest.fingerprint = null;
            interest.sampled = 0;
            inspectionVersion++;
        }
    }

    internal void PumpInspection()
    {
        Refresh();
        UpdateHistoryTargets();
        if (m_pendingInspection is { } pending)
        {
            if (!pending.read.IsCompleted)
            {
                return;
            }
            m_pendingInspection = null;
            ScriptExecutionInspection? result = pending.read.IsCompletedSuccessfully ? pending.read.Result : null;
            _ = pending.read.Exception;
            if (m_inspections.TryGetValue(pending.reference, out InspectionInterest? interest)
                && ReferenceEquals(interest, pending.interest) && interest.sampled != 0
                && interest.editVersion == execution.sceneEditVersion
            ) {
                if (!string.Equals(interest.fingerprint, result?.fingerprint, StringComparison.Ordinal) || !interest.received)
                {
                    interest.snapshot = result is null ? null : Array.AsReadOnly(
                        result.properties
                            .Select(property => Capture(pending.reference, property))
                            .ToArray()
                    );
                    interest.fingerprint = result?.fingerprint;
                    interest.received = true;
                    inspectionVersion++;
                }
            }
        }
        if (m_identity is not { } identity)
        {
            return;
        }
        long now = Stopwatch.GetTimestamp();
        EditorObjectReference? next = null;
        long oldest = long.MaxValue;
        foreach ((EditorObjectReference reference, InspectionInterest interest) in m_inspections)
        {
            if (interest.sampled < oldest && (interest.sampled == 0
                || (interest.frame != execution.acknowledgedFrame && Stopwatch.GetElapsedTime(interest.sampled, now) >= RESAMPLE_INTERVAL)
                || interest.editVersion != execution.sceneEditVersion)
            ) {
                oldest = interest.sampled;
                next = reference;
            }
        }
        if (next is { } target && execution.TryReadSceneInspection(
            identity,
            new ScriptExecutionSceneTarget(target.persistentID, target.runtimeIdentity.runtimeID)
        ) is { } read
        ) {
            InspectionInterest interest = m_inspections[target];
            interest.sampled = now;
            interest.frame = execution.acknowledgedFrame;
            interest.editVersion = execution.sceneEditVersion;
            m_pendingInspection = (target, interest, read);
        }
    }

    internal bool HasCurrentInspection(EditorObjectReference target)
        => m_inspections.TryGetValue(target, out InspectionInterest? interest) && interest.received
           && interest.editVersion == execution.sceneEditVersion && interest.frame == execution.acknowledgedFrame
           && m_pendingInspection?.interest != interest;

    internal ScenePropertySnapshot? FindProperty(
        EditorObjectReference target,
        string name
    ) => m_inspections.GetValueOrDefault(target)?.snapshot?.FirstOrDefault(property => property.inspection.name == name);

    private void ResetInspection()
    {
        m_inspections.Clear();
        m_historyTargets.Clear();
        m_historyTargetsDirty = true;
        inspectionVersion++;
    }

    private void UpdateHistoryTargets()
    {
        if (!m_historyTargetsDirty)
        {
            return;
        }
        m_historyTargetsDirty = false;
        HashSet<EditorObjectReference> next = [];
        foreach (HistoryInspectionLease observation in m_historyInspections)
        {
            if (m_identity is not { } current || current.generation == observation.generation
                || !execution.PreservesCheckpoint(observation.sessionID, observation.generation)
            ) {
                continue;
            }
            foreach ((Guid id, PlaySceneHistoryData.PropertyBinding binding) in observation.targets)
            {
                if (m_persistentTargets.GetValueOrDefault(id) is { } target && binding.MatchesOwner(target))
                {
                    next.Add(target.reference);
                    if (!m_inspections.ContainsKey(target.reference))
                    {
                        m_inspections.Add(target.reference, new InspectionInterest());
                    }
                }
            }
        }
        foreach (EditorObjectReference reference in m_historyTargets)
        {
            if (!next.Contains(reference) && m_inspections.GetValueOrDefault(reference) is { consumers: 0 })
            {
                m_inspections.Remove(reference);
                inspectionVersion++;
            }
        }
        m_historyTargets = next;
    }

    private void RemoveRetiredInspections()
    {
        m_historyTargetsDirty = true;
        foreach (EditorObjectReference reference in m_inspections.Keys.ToArray())
        {
            if (!m_targets.ContainsKey(reference))
            {
                m_inspections.Remove(reference);
            }
        }
    }

    private static ScenePropertySnapshot Capture(
        EditorObjectReference target,
        ScriptExecutionProperty property
    ) => new(
        target,
        new InspectionPropertyState(
            property.name,
            property.label,
            property.tooltip,
            property.isVisible,
            property.readOnlyReason.Length != 0,
            property.minimum,
            property.maximum,
            property.conditionMembers
        ),
        Array.AsReadOnly(
            property.contracts.Select(static contract => new EditorActionValueContract(
                contract.contract,
                Enum.Parse<EditorActionValueKind>(contract.kind),
                contract.elementContract,
                contract.keyContract,
                contract.members.Select(
                    static member => new EditorActionValueMember(member.name, member.contract, member.canEncode, member.canDecode)
                ),
                contract.names,
                contract.reason
            )).ToArray()
        ),
        property.json,
        property.unavailableReason,
        readOnlyReason: property.readOnlyReason,
        requiresPausedPlay: true
    );

    private sealed class InspectionLease(
        PlaySceneHierarchy owner,
        EditorObjectReference reference,
        InspectionInterest interest
    ) : IDisposable
    {
        private bool m_disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            m_disposed = true;
            if (--interest.consumers == 0 && !owner.m_historyTargets.Contains(reference)
                && owner.m_inspections.GetValueOrDefault(reference) == interest
            ) {
                owner.m_inspections.Remove(reference);
                owner.inspectionVersion++;
            }
        }
    }

    private sealed class HistoryInspectionLease(
        PlaySceneHierarchy owner,
        Guid sessionID,
        long generation,
        ImmutableArray<(Guid id, PlaySceneHistoryData.PropertyBinding binding)> targets
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => owner.m_historyTargetsDirty |= owner.m_historyInspections.Remove(this);

        internal Guid sessionID { get; } = sessionID;
        internal long generation { get; } = generation;
        internal ImmutableArray<(Guid id, PlaySceneHistoryData.PropertyBinding binding)> targets { get; } = targets;
    }

    private sealed class InspectionInterest
    {
        internal int consumers;
        internal long sampled;
        internal long frame;
        internal ulong editVersion;
        internal bool received;
        internal string? fingerprint;
        internal IReadOnlyList<ScenePropertySnapshot>? snapshot;
    }
}
