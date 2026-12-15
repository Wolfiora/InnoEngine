using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Tracks the exact Play targets whose properties one Editor consumer displays.
/// </summary>
/// <remarks>
/// Use and dispose on the owning Editor thread. Another consumer may keep shared samples active.
/// </remarks>
public sealed class ScenePropertyProjectionInterest : IDisposable
{
    private readonly int m_ownerThread = Environment.CurrentManagedThreadId;
    private readonly Func<EditorObjectReference, IDisposable?> m_observe;
    private readonly Dictionary<EditorObjectReference, IDisposable> m_leases = [];
    private bool m_disposed;

    internal ScenePropertyProjectionInterest(Func<EditorObjectReference, IDisposable?> observe)
        => m_observe = observe;

    /// <summary>
    /// Replaces this consumer's current set of visible targets.
    /// </summary>
    /// <param name="targets">
    /// Exact Play references. Other targets do not schedule work.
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
                m_leases[reference].Dispose();
                m_leases.Remove(reference);
            }
        }
        foreach (EditorObjectReference reference in targets)
        {
            if (!m_leases.ContainsKey(reference) && m_observe(reference) is { } lease)
            {
                m_leases.Add(reference, lease);
            }
        }
    }

    /// <summary>
    /// Releases every target tracked by this consumer.
    /// </summary>
    /// <summary>
    /// Releases this consumer's targets without affecting other consumers.
    /// </summary>
    public void Dispose()
    {
        EnsureOwnerThread();
        m_disposed = true;
        foreach (IDisposable lease in m_leases.Values)
        {
            lease.Dispose();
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
