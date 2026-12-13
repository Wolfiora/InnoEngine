using System;
using System.Collections.Generic;
using System.Runtime.Loader;
using System.Threading;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Owns the process lifetime frame worker pool. The largest active domain sets the physical worker count.
/// Each domain leases a prefix of that pool and releases its lease after draining its frame.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Jobs.Tests.JobDomainTests"/>
/// </remarks>
internal sealed class FrameWorkerManager
{
    private readonly object m_lifecycle = new();
    private readonly JobComputeBudget m_compute = JobResourceManager.instance.compute;
    private readonly object m_dispatch;
    private readonly List<WorkerRuntime> m_workers = [];
    private readonly HashSet<FrameQueue> m_domains = [];
    private readonly LinkedList<FrameQueue> m_runnable = [];
    private readonly ExecutionSlot<JobDomain> m_current = new("job domain");
    private ExecutionContext? m_clean;

    private FrameWorkerManager()
    {
        m_dispatch = m_compute.sync;
        if (AssemblyLoadContext.GetLoadContext(typeof(FrameWorkerManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("Frame scheduling requires the shared Core.Jobs assembly.");
        }
    }

    internal static FrameWorkerManager instance { get; } = new();

    internal IDisposable Enter(JobDomain domain) => m_current.Enter(domain, threadAffine: true);

    internal bool IsCurrent(JobDomain domain) => m_current.TryGet(out JobDomain? current) && ReferenceEquals(current, domain);

    internal void Register(FrameQueue queue)
    {
        lock (m_lifecycle)
        {
            if (!m_domains.Add(queue))
            {
                throw new InvalidOperationException("The frame domain is already registered.");
            }

            int previous = m_workers.Count;
            try
            {
                lock (m_dispatch)
                {
                    m_workers.EnsureCapacity(queue.workerCount);
                    while (m_workers.Count < queue.workerCount)
                    {
                        var worker = new WorkerRuntime(m_workers.Count, this);
                        worker.thread.UnsafeStart();
                        m_workers.Add(worker);
                    }
                    while (m_clean is null)
                    {
                        Monitor.Wait(m_dispatch);
                    }
                }
            }
            catch
            {
                m_domains.Remove(queue);
                Shrink(previous);
                throw;
            }
        }
    }

    internal void Unregister(FrameQueue queue)
    {
        lock (m_lifecycle)
        {
            if (!m_domains.Remove(queue))
            {
                throw new InvalidOperationException("The frame domain has already retired.");
            }
            int required = 0;
            foreach (FrameQueue peer in m_domains)
            {
                required = Math.Max(required, peer.workerCount);
            }
            Shrink(required);
        }
    }

    internal void Enqueue(
        FrameQueue queue,
        JobRecord record
    ) {
        lock (m_dispatch)
        {
            queue.Enqueue(record, CurrentWorkerID());
            m_compute.QueueFrame();
            if (queue.count == 1)
            {
                m_runnable.AddLast(queue.node);
            }

            // A single pulse can wake a worker outside this domain's eligible prefix.
            Monitor.PulseAll(m_dispatch);
        }
    }

    internal JobRecord? TakeForHelper(FrameQueue queue)
    {
        lock (m_dispatch)
        {
            if (queue.count == 0) return null;

            m_compute.HelpFrame();
            return Take(queue, CurrentWorkerID());
        }
    }

    internal void Run(int workerID)
    {
        lock (m_dispatch)
        {
            // UnsafeStart supplies a clean context that helpers and inline batches can also borrow.
            m_clean ??= ExecutionContext.Capture();
            Monitor.PulseAll(m_dispatch);
        }
        while (WaitForJob(workerID) is { } job)
        {
            try
            {
                Execute(job);
            }
            finally
            {
                m_compute.Release(JobComputeBudget.FRAME, 1);
            }
        }
    }

    internal void Execute(JobRecord record)
        => ExecutionContext.Run(m_clean!, static state => ((JobRecord)state!).Execute(), record);

    internal void Invoke(Action callback)
        => ExecutionContext.Run(m_clean!, static state => ((Action)state!).Invoke(), callback);

    private int CurrentWorkerID()
    {
        Thread current = Thread.CurrentThread;
        for (int index = 0; index < m_workers.Count; index++)
        {
            if (ReferenceEquals(m_workers[index].thread, current)) return index;
        }
        return -1;
    }

    private void Shrink(int required)
    {
        if (required == m_workers.Count) return;

        List<WorkerRuntime> retiring;
        lock (m_dispatch)
        {
            retiring = m_workers.GetRange(required, m_workers.Count - required);
            m_workers.RemoveRange(required, retiring.Count);
            Monitor.PulseAll(m_dispatch);
        }
        foreach (WorkerRuntime worker in retiring)
        {
            worker.thread.Join();
        }
    }

    private JobRecord? WaitForJob(int workerID)
    {
        lock (m_dispatch)
        {
            while (workerID < m_workers.Count)
            {
                LinkedListNode<FrameQueue>? node = m_runnable.First;
                while (node is not null && workerID >= node.Value.workerCount)
                {
                    node = node.Next;
                }
                if (node is null)
                {
                    Monitor.Wait(m_dispatch);
                    continue;
                }
                if (m_compute.TryStartFrame()) return Take(node.Value, workerID);

                m_compute.WaitForFrameCapacity();
            }
            return null;
        }
    }

    private JobRecord Take(
        FrameQueue queue,
        int workerID
    ) {
        JobRecord record = queue.Dequeue(workerID);
        m_runnable.Remove(queue.node);
        if (queue.count != 0)
        {
            m_runnable.AddLast(queue.node);
        }
        return record;
    }
}
