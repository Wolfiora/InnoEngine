using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Inno.Core.Events;

namespace Inno.Editor.Interactions;

internal sealed class EditorEventJournal : IEditorEvents
{
    internal const int CAPACITY = 4096;

    private readonly Queue<EditorEventRecord> m_records = new();
    private readonly object m_sync = new();
    private long m_latest;

    /// <inheritdoc/>
    public long latestCursor
    {
        get
        {
            lock (m_sync)
            {
                return m_latest;
            }
        }
    }

    /// <inheritdoc/>
    public EditorEventPage Read(
        long after,
        IReadOnlyCollection<string> kinds,
        int count
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 1000);
        lock (m_sync)
        {
            long oldest = m_records.Count == 0 ? m_latest + 1 : m_records.Peek().cursor;
            List<EditorEventRecord> events = [];
            long next = Math.Max(after, m_latest);
            foreach (EditorEventRecord record in m_records)
            {
                if (record.cursor <= after || kinds.Count != 0 && !kinds.Contains(record.kind))
                {
                    continue;
                }
                if (events.Count == count)
                {
                    next = events[^1].cursor;
                    break;
                }
                events.Add(record);
            }
            return new EditorEventPage(events, next, after + 1 < oldest && after < m_latest);
        }
    }

    /// <inheritdoc/>
    public long Append(
        string kind,
        string name,
        string status,
        IReadOnlyDictionary<string, string>? values = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(status);
        ReadOnlyDictionary<string, string> copy = values is null || values.Count == 0
                                                  ? ReadOnlyDictionary<string, string>.Empty
                                                  : new Dictionary<string, string>(values, StringComparer.Ordinal).AsReadOnly();
        lock (m_sync)
        {
            var record = new EditorEventRecord(++m_latest, kind, DateTime.UtcNow, name, status, copy);
            m_records.Enqueue(record);
            if (m_records.Count > CAPACITY)
            {
                m_records.Dequeue();
            }
            return record.cursor;
        }
    }

    internal void Record(Event evnt)
    {
        if (evnt is not EditorActionCompletedEvent completed || completed.isPresentation)
        {
            return;
        }
        var values = new Dictionary<string, string>(completed.result.values, StringComparer.Ordinal)
        {
            ["area"] = completed.area,
            ["message"] = completed.result.message
        };
        Append(EditorEventKinds.ACTION, completed.action, completed.result.status.ToString(), values);
    }
}
