using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationArtifactStore(TimeProvider clock)
{
    private const int CONNECTION_RETAINED_BYTES = EditorAutomationProtocol.MAX_ARTIFACT_BYTES;
    private const int HOST_RETAINED_BYTES = 4 * CONNECTION_RETAINED_BYTES;
    private const int HOST_TRANSFERS = HOST_RETAINED_BYTES / CONNECTION_RETAINED_BYTES;
    private static readonly TimeSpan LIFETIME = TimeSpan.FromSeconds(60);
    private readonly Dictionary<Guid, Artifact> m_artifacts = [];
    private readonly Dictionary<Guid, ArtifactOmission> m_omissions = [];
    private readonly Dictionary<Guid, int> m_connectionBytes = [];
    private readonly HashSet<Guid> m_transferring = [];
    private readonly List<Guid> m_retired = [];
    private int m_hostBytes;

    internal EditorAutomationArtifactDisposition Retain(
        Guid requestID,
        Guid? connectionID,
        EditorActionArtifact payload
    ) {
        if (connectionID is not Guid owner)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }

        int connectionBytes = m_connectionBytes.GetValueOrDefault(owner);
        int byteCount = payload.byteCount;
        if (byteCount > CONNECTION_RETAINED_BYTES - connectionBytes
            || byteCount > HOST_RETAINED_BYTES - m_hostBytes
        ) {
            return new EditorAutomationArtifactDisposition.Omitted(
                EditorAutomationArtifactOmissionReason.QuotaExhausted
            );
        }
        m_connectionBytes[owner] = connectionBytes + byteCount;
        m_hostBytes += byteCount;
        bool committed = false;
        try
        {
            EditorActionArtifact? retained = payload.TakeBufferedBytes();
            if (retained is null)
            {
                return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
            }
            m_artifacts.Add(requestID, new Artifact(owner, retained, clock));
            committed = true;
            return new EditorAutomationArtifactDisposition.InlineAvailable();
        }
        finally
        {
            if (!committed)
            {
                ReleaseBytes(owner, byteCount);
            }
        }
    }

    internal EditorAutomationArtifactDisposition ReserveTransfer(
        Guid requestID,
        Guid connectionID,
        out Artifact? transfer
    ) {
        transfer = null;
        if (!m_artifacts.TryGetValue(requestID, out Artifact? artifact))
        {
            return OmissionFor(requestID, connectionID);
        }
        if (artifact.connectionID != connectionID)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        if (artifact.remainingLifetime <= TimeSpan.Zero)
        {
            Retire(requestID, EditorAutomationArtifactOmissionReason.Expired);
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.Expired);
        }
        if (m_transferring.Count >= HOST_TRANSFERS || !m_transferring.Add(connectionID))
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted);
        }
        artifact.isTransferring = true;
        transfer = artifact;
        return new EditorAutomationArtifactDisposition.InlineAvailable();
    }

    internal void ReleaseTransfer(Artifact artifact)
    {
        m_transferring.Remove(artifact.connectionID);
        artifact.isTransferring = false;
        if (!artifact.isRetained)
        {
            ReleaseBytes(artifact.connectionID, artifact.payload.byteCount);
        }
    }

    internal void Remove(Guid requestID)
    {
        m_omissions.Remove(requestID);
        RemoveBytes(requestID);
    }

    internal void Expire()
    {
        foreach ((Guid id, Artifact artifact) in m_artifacts)
        {
            if (artifact.remainingLifetime <= TimeSpan.Zero)
            {
                m_retired.Add(id);
            }
        }
        RemoveRetired(EditorAutomationArtifactOmissionReason.Expired);
    }

    internal void Disconnect(Guid connectionID)
    {
        // A pipe writer can still own the retired bytes until its pending flush unwinds.
        if (!m_connectionBytes.ContainsKey(connectionID))
        {
            return;
        }
        foreach ((Guid id, Artifact artifact) in m_artifacts)
        {
            if (artifact.connectionID == connectionID)
            {
                m_retired.Add(id);
            }
        }
        RemoveRetired(EditorAutomationArtifactOmissionReason.ReadFailure);
    }

    private void RemoveBytes(Guid requestID)
    {
        if (!m_artifacts.Remove(requestID, out Artifact? artifact))
        {
            return;
        }
        artifact.isRetained = false;
        if (!artifact.isTransferring)
        {
            ReleaseBytes(artifact.connectionID, artifact.payload.byteCount);
        }
    }

    private void ReleaseBytes(
        Guid connectionID,
        int byteCount
    ) {
        m_hostBytes -= byteCount;
        // Disconnect removes retained entries, not the balance of bytes still owned by a writer.
        int remaining = m_connectionBytes[connectionID] - byteCount;
        if (remaining == 0)
        {
            m_connectionBytes.Remove(connectionID);
        }
        else
        {
            m_connectionBytes[connectionID] = remaining;
        }
    }

    private void RemoveRetired(EditorAutomationArtifactOmissionReason reason)
    {
        foreach (Guid id in m_retired)
        {
            Retire(id, reason);
        }
        m_retired.Clear();
    }

    private void Retire(
        Guid requestID,
        EditorAutomationArtifactOmissionReason reason
    ) {
        if (!m_artifacts.TryGetValue(requestID, out Artifact? artifact))
        {
            return;
        }
        m_omissions[requestID] = new ArtifactOmission(artifact.connectionID, reason);
        RemoveBytes(requestID);
    }

    private EditorAutomationArtifactDisposition OmissionFor(
        Guid requestID,
        Guid connectionID
    ) => m_omissions.TryGetValue(requestID, out ArtifactOmission omission) && omission.connectionID == connectionID
         ? new EditorAutomationArtifactDisposition.Omitted(omission.reason)
         : new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);

    internal sealed class Artifact(
        Guid connectionID,
        EditorActionArtifact payload,
        TimeProvider clock
    ) {
        private readonly long m_retainedAt = clock.GetTimestamp();

        internal Guid connectionID { get; } = connectionID;
        internal EditorActionArtifact payload { get; } = payload;
        internal TimeSpan remainingLifetime => LIFETIME - clock.GetElapsedTime(m_retainedAt);
        internal bool isRetained { get; set; } = true;
        internal bool isTransferring { get; set; }
    }

    private readonly record struct ArtifactOmission(
        Guid connectionID,
        EditorAutomationArtifactOmissionReason reason
    );
}
