using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Retains immutable compiler inputs within one compiler engine. Only idle entries participate in eviction.
/// A compilation can always use its own input when the remaining budget cannot accommodate it.
/// </summary>
internal sealed class ScriptInputCache<TKey, TValue>(
    int entryLimit,
    long byteLimit
) where TKey : notnull
  where TValue : class
{
    private readonly Dictionary<TKey, Entry> m_entries = [];
    private readonly LinkedList<Entry> m_idle = [];
    private long m_bytes;

    internal Borrow BeginBorrow() => new(this);

    private bool TryAcquire(
        TKey key,
        [NotNullWhen(true)] out Entry? entry
    ) {
        lock (m_entries)
        {
            if (!m_entries.TryGetValue(key, out entry)) return false;

            if (entry.readers++ == 0)
            {
                m_idle.Remove(entry.node);
            }
            return true;
        }
    }

    private Entry? Admit(
        TKey key,
        TValue value,
        long bytes
    ) {
        if (bytes > byteLimit) return null;

        lock (m_entries)
        {
            if (m_entries.ContainsKey(key)) return null;

            while (m_entries.Count >= entryLimit || bytes > byteLimit - m_bytes)
            {
                if (m_idle.First is not { } oldest) return null;

                m_idle.RemoveFirst();
                m_entries.Remove(oldest.Value.key);
                m_bytes -= oldest.Value.bytes;
            }

            var entry = new Entry(key, value, bytes);
            m_entries.Add(key, entry);
            m_bytes += bytes;
            return entry;
        }
    }

    private void Release(List<Entry> entries)
    {
        lock (m_entries)
        {
            foreach (Entry entry in entries)
            {
                if (--entry.readers == 0)
                {
                    m_idle.AddLast(entry.node);
                }
            }
            entries.Clear();
        }
    }

    /// <summary>
    /// Pins inputs through one assembly's analysis and emit. The compiling caller owns this scope exclusively.
    /// </summary>
    internal sealed class Borrow(ScriptInputCache<TKey, TValue> cache) : IDisposable
    {
        private readonly List<Entry> m_entries = [];

        /// <inheritdoc/>
        public void Dispose() => cache.Release(m_entries);

        internal bool TryGet(
            TKey key,
            [NotNullWhen(true)] out TValue? value
        ) {
            if (!cache.TryAcquire(key, out Entry? entry))
            {
                value = null;
                return false;
            }
            m_entries.Add(entry);
            value = entry.value;
            return true;
        }

        internal void Store(
            TKey key,
            TValue value,
            long bytes
        ) {
            if (cache.Admit(key, value, bytes) is { } entry)
            {
                m_entries.Add(entry);
            }
        }
    }

    private sealed class Entry
    {
        internal Entry(
            TKey key,
            TValue value,
            long bytes
        ) {
            this.key = key;
            this.value = value;
            this.bytes = bytes;
            this.node = new LinkedListNode<Entry>(this);
        }

        internal TKey key { get; }
        internal TValue value { get; }
        internal long bytes { get; }
        internal LinkedListNode<Entry> node { get; }
        internal int readers { get; set; } = 1;
    }
}
