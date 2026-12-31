using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

internal sealed partial class PlaySceneProjection
{
    private const int INSPECTION_TARGET_LIMIT = 64;
    private static readonly TimeSpan RESAMPLE_INTERVAL = TimeSpan.FromMilliseconds(250);

    // First reads have the same sample time. Preserve registration order across lease turnover.
    private readonly OrderedDictionary<EditorObjectReference, InspectionInterest> m_inspections = [];
    private readonly HashSet<HistoryInspectionLease> m_historyInspections = [];
    private readonly List<PropertyRead> m_reads = [];
    private HashSet<EditorObjectReference> m_historyTargets = [];
    private (EditorObjectReference reference, InspectionInterest interest, Task<ScriptExecutionInspection?> read)? m_pendingInspection;
    private bool m_historyTargetsDirty;
    private bool m_running;

    internal ulong inspectionVersion { get; private set; }

    internal bool InspectionChanged(
        EditorObjectReference target,
        ulong previous
    ) => !m_inspections.TryGetValue(target, out InspectionInterest? interest) || interest.version > previous;

    internal Task<IReadOnlyList<ScenePropertySnapshot>> ReadPropertiesAsync(
        EditorObjectReference reference,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) {
        if (GetInspectionState(reference) == ScenePropertyProjectionState.Ready
            && m_inspections[reference].editVersion == execution.sceneEditVersion
        ) {
            return Task.FromResult(GetProperties(reference, offset, count));
        }
        if (ObserveInspection(reference) is not { } lease)
        {
            string reason = GetInspectionState(reference) == ScenePropertyProjectionState.Capacity
                            ? "Play property observation capacity reached."
                            : "The property target is unavailable.";
            throw new InvalidOperationException(reason);
        }
        var read = new PropertyRead(reference, offset, count, lease, cancellationToken);
        m_reads.Add(read);
        return read.completion.Task;
    }

    internal IDisposable? ObserveInspection(EditorObjectReference reference)
    {
        Refresh();
        if (!m_index.TryFind(reference, out SceneObjectSnapshot? target) || target.isMissing)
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
        if (interest.sampled == 0 && m_pendingInspection is null)
        {
            AdmitInspection();
        }
        return new InspectionLease(this, reference, interest);
    }

    internal IDisposable ObserveHistoryProperties(PlaySceneHistoryData data)
    {
        var lease = new HistoryInspectionLease(
            this,
            data.sessionID,
            data.generation,
            data.properties.Select(static entry => (entry.targetID, entry.binding)).Distinct().ToImmutableArray()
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
        if (!m_index.Contains(reference))
        {
            throw new ArgumentException("The exact target is not in the Play projection.", nameof(reference));
        }
        return m_inspections.GetValueOrDefault(reference)?.snapshot is { } snapshot
               ? Array.AsReadOnly(snapshot.Skip(offset).Take(count).Select(row => row.ForMode(execution.isRunning)).ToArray())
               : [];
    }

    internal ScenePropertyProjectionState GetInspectionState(EditorObjectReference reference)
    {
        Refresh();
        if (!m_index.TryFind(reference, out SceneObjectSnapshot? target))
        {
            return ScenePropertyProjectionState.Retired;
        }
        if (target.isMissing)
        {
            return ScenePropertyProjectionState.Unavailable;
        }
        return m_inspections.GetValueOrDefault(reference) switch
        {
            null when m_inspections.Values.Count(static entry => entry.consumers > 0) >= INSPECTION_TARGET_LIMIT
                => ScenePropertyProjectionState.Capacity,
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
                    isProjected: true,
                    requiresPause: row.requiresPause
                );
            }
            interest.snapshot = Array.AsReadOnly(rows);
            interest.fingerprint = null;
            interest.sampled = 0;
            interest.version = ++inspectionVersion;
        }
    }

    internal void PumpInspection()
    {
        Refresh();
        if (m_running != execution.isRunning)
        {
            m_running = execution.isRunning;
            inspectionVersion++;
            foreach (InspectionInterest interest in m_inspections.Values)
            {
                interest.version = inspectionVersion;
            }
        }
        UpdateHistoryTargets();
        CompleteReads();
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
                && interest.requestedVersion == execution.sceneEditVersion
            ) {
                interest.editVersion = interest.requestedVersion;
                if (!string.Equals(interest.fingerprint, result?.fingerprint, StringComparison.Ordinal) || !interest.received)
                {
                    AuthoringType? declaration = null;
                    if (interactions?.TryGetModule(out SceneQueries? queries) == true
                        && queries?.authoringManifest is { inspectors.Count: > 0 } manifest
                        && m_index.TryFind(pending.reference, out SceneObjectSnapshot? owner)
                    ) {
                        declaration = manifest.types.FirstOrDefault(type => type.id == owner.typeID);
                    }
                    interest.snapshot = result is null ? null : Array.AsReadOnly(
                        result.properties
                            .Select(property => Capture(pending.reference, property, declaration))
                            .ToArray()
                    );
                    interest.fingerprint = result?.fingerprint;
                    interest.received = true;
                    interest.version = ++inspectionVersion;
                }
            }
        }
        AdmitInspection();
    }

    private void AdmitInspection()
    {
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
            // A refresh does not retire the last published rows. Only a matching reply advances their version.
            interest.requestedVersion = execution.sceneEditVersion;
            m_pendingInspection = (target, interest, read);
        }
    }

    internal bool HasHistorySample(EditorObjectReference target)
    {
        if (!m_inspections.TryGetValue(target, out InspectionInterest? interest) || !interest.received
            || interest.editVersion != execution.sceneEditVersion
        ) {
            return false;
        }
        // Play keeps advancing between samples. The worker checks the expected value again before applying history.
        return execution.isRunning || interest.frame == execution.acknowledgedFrame && m_pendingInspection?.interest != interest;
    }

    internal ScenePropertySnapshot? FindProperty(
        EditorObjectReference target,
        string name
    ) => m_inspections.GetValueOrDefault(target)?.snapshot?.FirstOrDefault(property => property.inspection.name == name);

    private void CompleteReads(bool retiring = false)
    {
        for (int index = m_reads.Count - 1; index >= 0; index--)
        {
            PropertyRead read = m_reads[index];
            if (read.cancellationToken.IsCancellationRequested)
            {
                read.completion.TrySetCanceled(read.cancellationToken);
            }
            else if (retiring || !m_inspections.TryGetValue(read.target, out InspectionInterest? interest))
            {
                read.completion.TrySetException(new InvalidOperationException("The Play target has retired."));
            }
            else if (interest.received && interest.editVersion == execution.sceneEditVersion)
            {
                if (interest.snapshot is not null)
                {
                    read.completion.TrySetResult(GetProperties(read.target, read.offset, read.count));
                }
                else
                {
                    read.completion.TrySetException(new InvalidOperationException("Play properties unavailable."));
                }
            }
            else if (Stopwatch.GetElapsedTime(read.started) >= TimeSpan.FromSeconds(5))
            {
                read.completion.TrySetException(new InvalidOperationException("Timed out reading Play properties."));
            }
            else
            {
                continue;
            }
            read.lease.Dispose();
            m_reads.RemoveAt(index);
        }
    }

    private void ResetInspection()
    {
        CompleteReads(retiring: true);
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
                if (m_index.Find(id) is { } target && binding.MatchesOwner(target))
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
            if (!m_index.Contains(reference))
            {
                m_inspections.Remove(reference);
                inspectionVersion++;
            }
        }
    }

    private ScenePropertySnapshot Capture(
        EditorObjectReference target,
        ScriptExecutionProperty property,
        AuthoringType? declaration
    ) => new(
        target,
        new InspectionPropertyState(
            property.name,
            declaration?.fields.GetValueOrDefault(property.name)?.label ?? property.label,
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
        isProjected: true,
        requiresPause: property.requiresPause
    );

    private sealed record PropertyRead(
        EditorObjectReference target,
        int offset,
        int count,
        IDisposable lease,
        CancellationToken cancellationToken
    ) {
        internal long started { get; } = Stopwatch.GetTimestamp();

        internal TaskCompletionSource<IReadOnlyList<ScenePropertySnapshot>> completion { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
    }

    private sealed class InspectionLease(
        PlaySceneProjection owner,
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
        PlaySceneProjection owner,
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
        internal ulong version;
        internal int consumers;
        internal long sampled;
        internal long frame;
        internal ulong requestedVersion;
        internal ulong editVersion;
        internal bool received;
        internal string? fingerprint;
        internal IReadOnlyList<ScenePropertySnapshot>? snapshot;
    }
}
