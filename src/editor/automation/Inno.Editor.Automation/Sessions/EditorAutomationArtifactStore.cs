using System;
using System.Collections.Generic;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationArtifactStore
{
    private const int C_CONNECTION_BYTES = 16 * 1024 * 1024;
    private const int C_HOST_BYTES = 64 * 1024 * 1024;
    private static readonly TimeSpan LIFETIME = TimeSpan.FromSeconds(60);
    private readonly Dictionary<Guid, Artifact> m_artifacts = [];
    private readonly Dictionary<Guid, int> m_connectionBytes = [];
    private readonly List<Guid> m_retired = [];
    private int m_hostBytes;

    internal string? Retain(
        Guid requestID,
        Guid connectionID,
        string base64,
        int byteCount
    ) {
        int connectionBytes = m_connectionBytes.GetValueOrDefault(connectionID);
        if (byteCount <= 0 || byteCount > C_CONNECTION_BYTES - connectionBytes || byteCount > C_HOST_BYTES - m_hostBytes)
        {
            return null;
        }
        var bytes = new byte[byteCount];
        if (!Convert.TryFromBase64String(base64, bytes, out int written) || written != byteCount)
        {
            return null;
        }
        m_artifacts.Add(requestID, new Artifact(connectionID, bytes, TimeProvider.System.GetTimestamp()));
        m_connectionBytes[connectionID] = connectionBytes + byteCount;
        m_hostBytes += byteCount;
        return base64;
    }

    internal string? Read(
        Guid requestID,
        Guid connectionID
    ) {
        if (!m_artifacts.TryGetValue(requestID, out Artifact artifact) || artifact.connectionID != connectionID)
        {
            return null;
        }
        if (TimeProvider.System.GetElapsedTime(artifact.retainedAt) >= LIFETIME)
        {
            Remove(requestID);
            return null;
        }
        return Convert.ToBase64String(artifact.bytes);
    }

    internal void Remove(Guid requestID)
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
        RemoveRetired();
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
        RemoveRetired();
    }

    private void RemoveRetired()
    {
        foreach (Guid id in m_retired)
        {
            Remove(id);
        }
        m_retired.Clear();
    }

    private readonly record struct Artifact(
        Guid connectionID,
        byte[] bytes,
        long retainedAt
    );
}
