using System;
using System.Collections.Generic;

namespace Inno.Core.Jobs;

/// <summary>
/// Keeps injection and local work within one domain. The dispatch lock protects all deque operations.
/// </summary>
internal sealed class FrameQueue
{
    private readonly Queue<JobRecord> m_injected = [];
    private readonly LinkedList<JobRecord>[] m_local;

    internal FrameQueue(int workerCount)
    {
        this.node = new LinkedListNode<FrameQueue>(this);
        m_local = new LinkedList<JobRecord>[workerCount];
        for (int index = 0; index < workerCount; index++)
        {
            m_local[index] = [];
        }
    }

    internal LinkedListNode<FrameQueue> node { get; }
    internal int workerCount => m_local.Length;
    internal int count { get; private set; }

    internal void Enqueue(
        JobRecord record,
        int workerID
    ) {
        if (workerID >= 0 && workerID < workerCount)
        {
            m_local[workerID].AddLast(record.node);
        }
        else
        {
            m_injected.Enqueue(record);
        }
        count++;
    }

    internal JobRecord Dequeue(int workerID)
    {
        if (workerID >= 0 && workerID < workerCount && m_local[workerID].Last is { } local)
        {
            m_local[workerID].RemoveLast();
            count--;
            return local.Value;
        }
        if (m_injected.TryDequeue(out JobRecord? injected))
        {
            count--;
            return injected;
        }

        // A thief starts at the opposite end from the producer so nested continuations stay local.
        for (int offset = 1; offset <= workerCount; offset++)
        {
            LinkedList<JobRecord> victim = m_local[(workerID + offset) % workerCount];
            if (victim.First is not { } stolen) continue;

            victim.RemoveFirst();
            count--;
            return stolen.Value;
        }
        throw new InvalidOperationException("The runnable domain has no queued jobs.");
    }
}
