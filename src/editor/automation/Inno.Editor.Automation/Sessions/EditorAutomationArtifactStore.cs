using System;
using System.Collections.Generic;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationArtifactStore
{
    private const int C_CONNECTION_BYTES = 16 * 1024 * 1024;
    private const int C_HOST_BYTES = 64 * 1024 * 1024;
    private static readonly TimeSpan LIFETIME = TimeSpan.FromSeconds(60);
    private readonly Dictionary<Guid, Artifact> m_artifacts = [];
    private readonly Dictionary<Guid, ArtifactOmission> m_omissions = [];
    private readonly Dictionary<Guid, int> m_connectionBytes = [];
    private readonly List<Guid> m_retired = [];
    private int m_hostBytes;

    internal EditorAutomationArtifactDisposition Retain(
        Guid requestID,
        Guid? connectionID,
        string? base64,
        int byteCount,
        bool replyFits,
        out string? retainedBase64
    ) {
        retainedBase64 = null;
        if (byteCount <= 0)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        if (connectionID is not Guid owner)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        if (base64 is null)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        if (!replyFits)
        {
            return new EditorAutomationArtifactDisposition.Omitted(
                EditorAutomationArtifactOmissionReason.QuotaExhausted
            );
        }

        int connectionBytes = m_connectionBytes.GetValueOrDefault(owner);
        if (byteCount > C_CONNECTION_BYTES - connectionBytes || byteCount > C_HOST_BYTES - m_hostBytes)
        {
            return new EditorAutomationArtifactDisposition.Omitted(
                EditorAutomationArtifactOmissionReason.QuotaExhausted
            );
        }
        var bytes = new byte[byteCount];
        if (!Convert.TryFromBase64String(base64, bytes, out int written) || written != byteCount)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        m_artifacts.Add(requestID, new Artifact(owner, bytes, TimeProvider.System.GetTimestamp()));
        m_connectionBytes[owner] = connectionBytes + byteCount;
        m_hostBytes += byteCount;
        retainedBase64 = base64;
        return new EditorAutomationArtifactDisposition.InlineAvailable();
    }

    internal EditorAutomationArtifactDisposition Read(
        Guid requestID,
        Guid connectionID,
        out string? base64
    ) {
        base64 = null;
        if (!m_artifacts.TryGetValue(requestID, out Artifact artifact))
        {
            return OmissionFor(requestID, connectionID);
        }
        if (artifact.connectionID != connectionID)
        {
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure);
        }
        if (TimeProvider.System.GetElapsedTime(artifact.retainedAt) >= LIFETIME)
        {
            Retire(requestID, EditorAutomationArtifactOmissionReason.Expired);
            return new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.Expired);
        }
        base64 = Convert.ToBase64String(artifact.bytes);
        return new EditorAutomationArtifactDisposition.InlineAvailable();
    }

    internal void Remove(Guid requestID)
    {
        m_omissions.Remove(requestID);
        RemoveBytes(requestID);
    }

    internal void Expire()
    {
        long now = TimeProvider.System.GetTimestamp();
        foreach ((Guid id, Artifact artifact) in m_artifacts)
        {
            if (TimeProvider.System.GetElapsedTime(artifact.retainedAt, now) >= LIFETIME)
            {
                m_retired.Add(id);
            }
        }
        RemoveRetired(EditorAutomationArtifactOmissionReason.Expired);
    }

    internal void Disconnect(Guid connectionID)
    {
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
        if (!m_artifacts.Remove(requestID, out Artifact artifact))
        {
            return;
        }
        m_hostBytes -= artifact.bytes.Length;
        int remaining = m_connectionBytes[artifact.connectionID] - artifact.bytes.Length;
        if (remaining == 0)
        {
            m_connectionBytes.Remove(artifact.connectionID);
        }
        else
        {
            m_connectionBytes[artifact.connectionID] = remaining;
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
        if (!m_artifacts.TryGetValue(requestID, out Artifact artifact))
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

    private readonly record struct Artifact(
        Guid connectionID,
        byte[] bytes,
        long retainedAt
    );

    private readonly record struct ArtifactOmission(
        Guid connectionID,
        EditorAutomationArtifactOmissionReason reason
    );
}
