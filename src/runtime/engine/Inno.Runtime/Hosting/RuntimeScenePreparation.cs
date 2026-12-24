using System;
using System.Collections.Generic;
using Inno.Scene;

namespace Inno.Runtime;

/// <summary>
/// Owns the suspended scene set of a session before its first frame.
/// </summary>
public sealed class RuntimeScenePreparation : IDisposable
{
    private readonly RuntimeSession m_session;
    private readonly IDisposable m_suspension;
    private readonly List<(GameScene scene, ReadOnlyMemory<byte> payload)> m_previous = [];
    private bool m_disposed;

    internal RuntimeScenePreparation(RuntimeSession session)
    {
        m_session = session;
        m_suspension = session.scenes.SuspendLifecycle();
    }

    /// <summary>
    /// Applies a complete checkpoint while retaining scenes whose immutable buffer and position are unchanged.
    /// </summary>
    /// <param name="payloads">
    /// Ordered scene buffers. Keep each buffer immutable until the next successful restore or disposal.
    /// </param>
    /// <param name="activeSceneID">
    /// The active scene in this checkpoint, or null to activate the first scene when present.
    /// </param>
    /// <param name="sameDeployment">
    /// Restore the exact running instances from a matching deployment.
    /// </param>
    /// <remarks>
    /// Call on the session owner. A failed restore requires discarding this candidate session.
    /// </remarks>
    public void Restore(
        IReadOnlyList<ReadOnlyMemory<byte>> payloads,
        Guid? activeSceneID,
        bool sameDeployment = false
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_session.RestoreSceneSetCore(payloads, activeSceneID, null, null, m_previous, sameDeployment);
        IReadOnlyList<GameScene> loaded = m_session.scenes.loadedScenes;
        m_previous.Clear();
        for (int index = 0; index < payloads.Count; index++)
        {
            m_previous.Add((loaded[index], payloads[index]));
        }
    }

    /// <summary>
    /// Releases the checkpoint buffers and allows lifecycle dispatch on the next frame.
    /// </summary>
    public void Dispose()
    {
        if (!m_disposed)
        {
            m_disposed = true;
            m_previous.Clear();
            m_suspension.Dispose();
            m_session.EndScenePreparation();
        }
    }
}
