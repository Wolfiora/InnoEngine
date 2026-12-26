using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Tracks published Edit conditions and the Play targets whose properties one Editor consumer displays.
/// </summary>
/// <remarks>
/// Use and dispose on the owning Editor thread. Another consumer may keep shared samples active.
/// </remarks>
public sealed class ScenePropertyObservation : IDisposable
{
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<EditorObjectReference, IDisposable?> m_observe;
    private readonly Dictionary<EditorObjectReference, IDisposable?> m_leases = [];
    private readonly SceneQueries m_queries;
    private ulong? m_version;
    private ulong m_conditionVersion;
    private bool m_disposed;

    internal ScenePropertyObservation(
        SceneQueries queries,
        Func<EditorObjectReference, IDisposable?> observe
    ) {
        m_queries = queries;
        m_conditionVersion = queries.conditionVersion;
        m_observe = observe;
    }

    /// <summary>
    /// Replaces this consumer's current set of visible targets.
    /// </summary>
    /// <param name="targets">
    /// Exact scene references. Only Play targets need an ongoing inspection lease.
    /// </param>
    public void SetTargets(IReadOnlyCollection<EditorObjectReference> targets)
    {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(targets);
        if (m_leases.Count != 0)
        {
            foreach (EditorObjectReference reference in m_leases.Keys.Where(reference => !targets.Contains(reference)).ToArray())
            {
                m_leases[reference]?.Dispose();
                m_leases.Remove(reference);
                m_version = null;
            }
        }
        foreach (EditorObjectReference reference in targets)
        {
            if (!m_leases.ContainsKey(reference))
            {
                IDisposable? lease = m_observe(reference);
                if (lease is null && m_queries.playPropertyVersion.HasValue) continue;
                m_leases.Add(reference, lease);
                m_version = null;
            }
        }
    }

    /// <summary>
    /// Consumes a new local publication without waiting for worker input. Read rows and per-target
    /// availability through the owning queries during this Editor update.
    /// </summary>
    /// <returns>
    /// Whether this consumer should refresh its selection.
    /// </returns>
    public bool TryReadChanges()
    {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ulong? version = m_queries.playPropertyVersion;
        bool changed = version != m_version;
        if (!version.HasValue && m_conditionVersion != m_queries.conditionVersion)
        {
            changed |= m_leases.Keys.Any(reference => m_queries.ConditionsChanged(reference, m_conditionVersion));
        }
        m_version = version;
        m_conditionVersion = m_queries.conditionVersion;
        return changed;
    }

    /// <summary>
    /// Releases this consumer's targets without affecting other consumers.
    /// </summary>
    public void Dispose()
    {
        EnsureOwnerThread();
        m_disposed = true;
        foreach (IDisposable? lease in m_leases.Values)
        {
            lease?.Dispose();
        }
        m_leases.Clear();
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThread)
        {
            throw new InvalidOperationException("Property projection interest requires its Editor owner thread.");
        }
    }
}
