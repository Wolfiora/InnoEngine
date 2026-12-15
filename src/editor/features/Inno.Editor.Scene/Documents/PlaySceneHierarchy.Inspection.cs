using System;
using System.Collections.Generic;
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
    private (EditorObjectReference reference, InspectionInterest interest, Task<ScriptExecutionInspection?> read)? m_pendingInspection;

    internal ulong inspectionVersion { get; private set; }

    internal IDisposable? ObserveInspection(EditorObjectReference reference)
    {
        Refresh();
        if (!m_targets.TryGetValue(reference, out SceneObjectSnapshot? target) || target.isMissing)
        {
            return null;
        }
        if (!m_inspections.TryGetValue(reference, out InspectionInterest? interest))
        {
            if (m_inspections.Count >= INSPECTION_TARGET_LIMIT)
            {
                return null;
            }
            m_inspections.Add(reference, interest = new InspectionInterest());
        }
        interest.consumers++;
        return new InspectionLease(this, reference, interest);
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

    internal void PumpInspection()
    {
        Refresh();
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
                && ReferenceEquals(interest, pending.interest)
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

    internal ScenePropertySnapshot? FindProperty(
        EditorObjectReference target,
        string name
    ) => m_inspections.GetValueOrDefault(target)?.snapshot?.FirstOrDefault(property => property.inspection.name == name);

    private void ResetInspection()
    {
        m_inspections.Clear();
        inspectionVersion++;
    }

    private void RemoveRetiredInspections()
    {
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
            if (--interest.consumers == 0 && owner.m_inspections.GetValueOrDefault(reference) == interest)
            {
                owner.m_inspections.Remove(reference);
                owner.inspectionVersion++;
            }
        }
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
