using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Owns a frame graph, admission counters and ready queues. Only the ready queues cross the worker dispatch lock.
/// </summary>
internal sealed class JobDomain
{
    private static readonly Action<object?> NOOP = static _ => {};
    private static readonly Action<object?> ACTION_INVOKER = static state => ((Action)state!).Invoke();
    private static readonly Action<object?> PARALLEL_RANGE_INVOKER = static state => ((Batch)state!).Execute();

    private readonly Guid m_id = Guid.NewGuid();
    private readonly int m_ownerThreadID = Environment.CurrentManagedThreadId;
    private readonly object m_gate = new();
    private readonly MainThreadWorkQueue m_mainThreadQueue;
    private readonly int m_capacity;
    private readonly int m_inlineBatchThreshold;
    private readonly List<JobRecord> m_slots = [];
    private readonly Queue<JobRecord> m_inlineQueue = [];
    private readonly List<Exception> m_shutdownFailures = [];
    private readonly FrameWorkerManager m_workers = FrameWorkerManager.instance;
    private int m_count;
    private int m_peak;
    private long m_rejected;
    private long m_version;
    private bool m_active;
    private bool m_closing;
    private bool m_retiring;
    private volatile bool m_disposed;

    internal JobDomain(
        int workerCount,
        JobSchedulerOptions options
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(options.inlineBatchThreshold);

        m_mainThreadQueue = options.CreateMainThreadQueue();
        m_capacity = options.ResolveFrameCapacity();
        m_inlineBatchThreshold = options.inlineBatchThreshold;
        this.workerCount = workerCount;
        if (workerCount > 0)
        {
            this.ready = new FrameQueue(workerCount);
            m_workers.Register(ready);
        }
    }

    internal int workerCount { get; }
    internal FrameQueue? ready { get; }

    internal JobSchedulerStatistics statistics
    {
        get
        {
            lock (m_gate)
            {
                return m_mainThreadQueue.statistics with
                {
                    frameJobs = m_count,
                    peakFrameJobs = m_peak,
                    rejectedJobs = m_rejected
                };
            }
        }
    }

    internal void BeginFrame()
    {
        EnsureOwner();
        lock (m_gate)
        {
            if (m_active || m_retiring)
            {
                throw new InvalidOperationException("Cannot open a frame while the domain is active or retiring.");
            }
            m_version = checked(m_version + 1);
            m_active = true;
        }
    }

    internal void EndFrame()
    {
        EnsureOwner();
        if (m_workers.IsCurrent(this))
        {
            throw new InvalidOperationException("A job cannot end its own frame.");
        }
        lock (m_gate)
        {
            EnsureActive();
            m_closing = true;
        }

        // A running parent may submit more children. Recheck the upper bound after each completion.
        List<Exception>? failures = null;
        for (int index = 0; ; index++)
        {
            JobHandle handle;
            lock (m_gate)
            {
                if (index == m_count)
                {
                    for (int slot = 0; slot < m_count; slot++)
                    {
                        m_slots[slot].failure = null;
                    }
                    m_count = 0;
                    m_active = false;
                    m_closing = false;
                    break;
                }
                handle = new JobHandle(m_id, index, m_version);
            }
            try
            {
                Complete(handle);
            }
            catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException("One or more jobs failed during EndFrame.", failures);
        }
    }

    internal JobHandle Schedule(Action job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Schedule(ACTION_INVOKER, job, []);
    }

    internal JobHandle Schedule(
        Action<object?> job,
        object? state,
        ReadOnlySpan<JobHandle> dependencies
    ) {
        ArgumentNullException.ThrowIfNull(job);
        EnsureAccess();

        lock (m_gate)
        {
            EnsureAdmission();
            JobHandle[] validated = dependencies.ToArray();
            Validate(validated);
            RequireCapacity(1);

            int index = m_count;
            JobRecord record = Allocate(job, state, ExecutionScopeManager.instance.Capture());
            foreach (JobHandle dependency in validated)
            {
                JobRecord prerequisite = m_slots[dependency.index];
                if (prerequisite.isCompleted) continue;

                prerequisite.dependents.Add(record);
                record.remainingDependencies++;
            }
            if (record.remainingDependencies == 0)
            {
                Queue(record);
            }
            return new JobHandle(m_id, index, m_version);
        }
    }

    internal JobHandle CombineDependencies(ReadOnlySpan<JobHandle> dependencies) => Schedule(NOOP, null, dependencies);

    internal JobHandle ParallelFor(
        int length,
        int batchSize,
        Action<int, int> body
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentNullException.ThrowIfNull(body);
        EnsureAccess();
        if (length == 0) return CombineDependencies([]);

        int batches = 1 + (length - 1) / batchSize;
        bool inline = ready is not null && batches <= m_inlineBatchThreshold;
        JobRecord[]? immediate = null;
        JobHandle handle;
        lock (m_gate)
        {
            EnsureAdmission();
            RequireCapacity((long)batches + 1);

            ExecutionScopeSnapshot scope = ExecutionScopeManager.instance.Capture();
            int first = m_count;
            for (int start = 0; start < length;)
            {
                int end = start + Math.Min(batchSize, length - start);
                var range = new Batch(body, start, end);
                Allocate(PARALLEL_RANGE_INVOKER, range, scope);
                start = end;
            }

            handle = new JobHandle(m_id, m_count, m_version);
            JobRecord barrier = Allocate(NOOP, null, scope);
            barrier.remainingDependencies = batches;
            if (inline)
            {
                immediate = new JobRecord[batches];
            }
            for (int index = 0; index < batches; index++)
            {
                JobRecord record = m_slots[first + index];
                record.dependents.Add(barrier);
                if (immediate is null)
                {
                    Queue(record);
                }
                else
                {
                    immediate[index] = record;
                }
            }
        }

        if (immediate is not null)
        {
            foreach (JobRecord record in immediate)
            {
                m_workers.Execute(record);
            }
        }
        return handle;
    }

    internal void Complete(JobHandle handle)
    {
        EnsureAccess();
        while (true)
        {
            JobRecord? next;
            lock (m_gate)
            {
                Validate(handle);
                JobRecord record = m_slots[handle.index];
                if (record.isCompleted)
                {
                    if (record.failure is not null)
                    {
                        throw new InvalidOperationException("Job execution failed.", record.failure);
                    }
                    return;
                }

                if (ready is null)
                {
                    if (!m_inlineQueue.TryDequeue(out next))
                    {
                        throw new InvalidOperationException("No executable jobs are available while waiting for completion.");
                    }
                }
                else
                {
                    next = m_workers.TakeForHelper(ready);
                    if (next is null)
                    {
                        Monitor.Wait(m_gate);
                        continue;
                    }
                }
            }
            if (ready is null)
            {
                next.Execute();
            }
            else
            {
                m_workers.Execute(next);
            }
        }
    }

    internal void CompleteAll(ReadOnlySpan<JobHandle> handles)
    {
        EnsureAccess();
        // A helping callback can mutate the caller's array while the first handle is being completed.
        JobHandle[] validated = handles.ToArray();
        lock (m_gate)
        {
            Validate(validated);
        }
        foreach (JobHandle handle in validated)
        {
            Complete(handle);
        }
    }

    internal void EnqueueMainThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfDisposed();

        ExecutionScopeSnapshot scope = ExecutionScopeManager.instance.Capture();
        if (!m_mainThreadQueue.TryEnqueue(Dispatch))
        {
            throw new InvalidOperationException("The main-thread callback queue is at capacity or retiring.");
        }

        void Dispatch()
        {
            if (ready is null)
            {
                scope.Run(Invoke);
            }
            else
            {
                m_workers.Invoke(() => scope.Run(Invoke));
            }
        }

        void Invoke()
        {
            using IDisposable binding = m_workers.Enter(this);
            action();
        }
    }

    internal void DrainMainThreadQueue()
    {
        EnsureOwner();
        m_mainThreadQueue.Drain();
    }

    internal void Dispose()
    {
        if (m_disposed) return;
        EnsureOwner();
        if (m_workers.IsCurrent(this))
        {
            throw new RetirementPendingException("A callback cannot retire its own domain.");
        }
        m_retiring = true;
        try
        {
            if (m_active)
            {
                EndFrame();
            }
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_shutdownFailures.Add(exception);
        }

        try
        {
            m_mainThreadQueue.Close();
        }
        catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            m_shutdownFailures.Add(exception);
        }

        lock (m_gate)
        {
            m_disposed = true;
            m_slots.Clear();
        }
        if (ready is not null)
        {
            m_workers.Unregister(ready);
        }
        if (m_shutdownFailures.Count > 0)
        {
            var failure = new AggregateException("Job retirement completed with failed frame work.", m_shutdownFailures);
            m_shutdownFailures.Clear();
            throw failure;
        }
    }

    internal void Finish(
        JobRecord record,
        Exception? failure
    ) {
        lock (m_gate)
        {
            record.failure = failure;
            record.isCompleted = true;
            foreach (JobRecord dependent in record.dependents)
            {
                dependent.remainingDependencies--;
                if (dependent.remainingDependencies == 0)
                {
                    Queue(dependent);
                }
            }
            record.dependents.Clear();
            Monitor.PulseAll(m_gate);
        }
    }

    private void Validate(ReadOnlySpan<JobHandle> handles)
    {
        foreach (JobHandle handle in handles)
        {
            Validate(handle);
        }
    }

    private void Validate(JobHandle handle)
    {
        if (!handle.isValid)
        {
            throw new ArgumentException("Handle is invalid.", nameof(handle));
        }
        if (handle.domainID != m_id)
        {
            throw new InvalidOperationException("Job handle belongs to a different scheduler domain.");
        }
        if (!m_active || handle.version != m_version || handle.index >= m_count)
        {
            throw new InvalidOperationException("Job handle is stale or no longer valid.");
        }
    }

    private void RequireCapacity(long count)
    {
        if (count > m_capacity - m_count)
        {
            m_rejected += count;
            JobResourceManager.instance.compute.Reject(JobComputeBudget.FRAME, count);
            throw new InvalidOperationException("The frame job capacity has been reached.");
        }
    }

    private JobRecord Allocate(
        Action<object?> job,
        object? state,
        ExecutionScopeSnapshot scope
    ) {
        if (m_count == m_slots.Count)
        {
            m_slots.Add(new JobRecord(this));
        }
        JobRecord record = m_slots[m_count++];
        record.Prepare(job, state, scope);
        m_peak = Math.Max(m_peak, m_count);
        return record;
    }

    private void Queue(JobRecord record)
    {
        if (ready is null)
        {
            m_inlineQueue.Enqueue(record);
        }
        else
        {
            m_workers.Enqueue(ready, record);
            Monitor.PulseAll(m_gate);
        }
    }

    private void EnsureActive()
    {
        if (!m_active)
        {
            throw new InvalidOperationException("The scheduler requires an active frame. Call BeginFrame() first.");
        }
    }

    private void EnsureAdmission()
    {
        EnsureActive();
        if (m_closing && !m_workers.IsCurrent(this))
        {
            throw new InvalidOperationException("The frame is already closing.");
        }
    }

    private void EnsureAccess()
    {
        ThrowIfDisposed();
        if (ready is null)
        {
            EnsureOwner();
        }
    }

    private void EnsureOwner()
    {
        ThrowIfDisposed();
        if (Environment.CurrentManagedThreadId != m_ownerThreadID)
        {
            throw new InvalidOperationException("This operation must be executed on the scheduler owner thread.");
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(m_disposed, this);

    private sealed record Batch(
        Action<int, int> body,
        int start,
        int end
    ) {
        internal void Execute() => body(start, end);
    }
}
