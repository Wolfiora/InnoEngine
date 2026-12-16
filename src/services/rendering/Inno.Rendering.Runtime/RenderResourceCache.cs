using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Core.Execution;

namespace Inno.Rendering.Runtime;

internal sealed class RenderResourceCache<TKey, TEntry>(
    Action<TEntry> release,
    int capacity,
    Func<bool> deferRetirement
) : IEnumerable<KeyValuePair<TKey, TEntry>>, IDisposable
    where TKey : notnull
    where TEntry : class
{
    private readonly Dictionary<TKey, TEntry> m_entries = [];
    private readonly Queue<TEntry> m_retiring = [];
    private readonly List<Exception> m_failures = [];
    private RetirementBarrier? m_barrier;
    private bool m_stopping;
    private long m_rejected;
    private int m_peak;

    /// <summary>
    /// Releases the resources owned by this implementation.
    /// </summary>
    public void Dispose()
    {
        if (!m_stopping)
        {
            m_stopping = true;
            foreach (TEntry entry in m_entries.Values)
            {
                m_retiring.Enqueue(entry);
            }
            m_entries.Clear();
        }
        Drain();
    }

    /// <summary>
    /// Gets an enumerator required by the implemented contract.
    /// </summary>
    /// <returns>
    /// The validated ienumeratorkey value pairtkey, tentry that represents the completed operation.
    /// </returns>
    public Dictionary<TKey, TEntry>.Enumerator GetEnumerator() => m_entries.GetEnumerator();

    IEnumerator<KeyValuePair<TKey, TEntry>> IEnumerable<KeyValuePair<TKey, TEntry>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal IEnumerable<TEntry> values => m_entries.Values;
    internal int count => m_entries.Count;
    internal int pendingCount => m_retiring.Count;
    internal int peakCount => m_peak;
    internal long rejectedCount => m_rejected;

    internal bool TryGetValue(
        TKey key,
        [NotNullWhen(true)] out TEntry? value
    ) => m_entries.TryGetValue(key, out value);

    internal void RequireCapacity(TKey key)
    {
        ObjectDisposedException.ThrowIf(m_stopping, this);
        Drain();
        // Keep a bounded replacement allowance while graph declarations retain older handles.
        if ((long)m_entries.Count + m_retiring.Count >= 2L * capacity
            || (!m_entries.ContainsKey(key) && m_entries.Count >= capacity)
        ) {
            m_rejected++;
            throw new InvalidOperationException($"Rendering resource capacity {capacity} has been reached.");
        }
    }

    internal void Replace(
        TKey key,
        TEntry candidate
    ) {
        if (m_entries.TryGetValue(key, out TEntry? previous))
        {
            m_retiring.Enqueue(previous);
        }
        m_entries[key] = candidate;
        m_peak = Math.Max(m_peak, m_entries.Count);
    }

    internal void Release(TKey key)
    {
        if (m_entries.Remove(key, out TEntry? entry))
        {
            m_retiring.Enqueue(entry);
        }
        Drain();
    }

    internal void Sweep(Func<TEntry, bool> unused)
    {
        Drain();
        foreach (TKey key in m_entries.Where(pair => unused(pair.Value)).Select(pair => pair.Key).ToArray())
        {
            Release(key);
        }
    }

    internal void Drain()
    {
        // Replaced entries can still be referenced by earlier declarations in the same graph.
        if (m_retiring.Count > 0 && !m_stopping && deferRetirement())
        {
            return;
        }
        List<Exception> failures = m_failures;
        while (m_retiring.TryPeek(out TEntry? entry))
        {
            m_barrier ??= new RetirementBarrier("Rendering resource replacement");
            try
            {
                if (!m_barrier.TryComplete(() => release(entry)))
                {
                    throw new RetirementPendingException("A retired GPU resource still owns unfinished work.");
                }
            }
            catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
            {
                if (failures.Count != 0)
                {
                    throw new AggregateException("GPU retirement is pending after completed failures.", [.. failures, pending]);
                }
                throw;
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
            m_retiring.Dequeue();
            m_barrier = null;
        }
        if (failures.Count != 0)
        {
            var failure = new AggregateException("GPU resources retired with completed failures.", failures);
            failures.Clear();
            throw failure;
        }
    }
}
