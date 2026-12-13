using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using ComputeRequest = (string role, System.Threading.Tasks.TaskCompletionSource<int> completion);
using ComputeState = (int capacity, int inUse, int peak, bool isPlaying, bool frameTurn, int frameWaiters);
using RoleState = (int limit, int inUse, int peak, int queued, long rejected);

namespace Inno.Core.Jobs;

/// <summary>
/// Shares only framework types across load contexts. Frame dispatch and admission use the same monitor
/// so a worker never removes a job before it has a grant, and owner helpers can still drain ready jobs.
/// </summary>
internal sealed class JobComputeBudget
{
    internal const string FRAME = "Frame";
    internal const string BACKGROUND = "Background";
    internal const string IO = "IO";
    private const int MAX_ROLES = 32;

    private readonly StrongBox<ComputeState> m_state;
    private readonly Dictionary<string, RoleState> m_roles;
    private readonly LinkedList<ComputeRequest> m_pending;

    internal JobComputeBudget(
        Dictionary<string, object> admission,
        int capacity
    ) {
        lock (admission)
        {
            if (admission.TryGetValue("Compute", out object? shared))
            {
                m_state = (StrongBox<ComputeState>)shared;
                m_roles = (Dictionary<string, RoleState>)admission["ComputeRoles"];
                m_pending = (LinkedList<ComputeRequest>)admission["ComputeQueue"];
                return;
            }

            m_state = new StrongBox<ComputeState>((capacity, 0, 0, false, true, 0));
            m_roles = new Dictionary<string, RoleState>(StringComparer.Ordinal)
            {
                [FRAME] = (int.MaxValue, 0, 0, 0, 0),
                [BACKGROUND] = (int.MaxValue, 0, 0, 0, 0),
                [IO] = (int.MaxValue, 0, 0, 0, 0)
            };
            m_pending = new LinkedList<ComputeRequest>();
            admission.Add("Compute", m_state);
            admission.Add("ComputeRoles", m_roles);
            admission.Add("ComputeQueue", m_pending);
        }
    }

    internal object sync => m_pending;
    internal int capacity => Volatile.Read(ref m_state.Value.capacity);

    internal void Configure(
        int allowance,
        bool isPlaying
    ) {
        lock (sync)
        {
            m_state.Value.capacity = allowance;
            m_state.Value.isPlaying = isPlaying;
            Dispatch();
        }
    }

    internal JobComputeStatistics GetStatistics()
    {
        lock (sync)
        {
            int queued = 0;
            long rejected = 0;
            var roles = new List<JobComputeRoleStatistics>(m_roles.Count);
            foreach ((string role, RoleState counters) in m_roles)
            {
                queued += counters.queued;
                rejected += counters.rejected;
                int limit = role == FRAME ? capacity : Math.Min(counters.limit, backgroundCapacity);
                var statistics = new JobComputeRoleStatistics(
                    role,
                    limit,
                    counters.inUse,
                    counters.peak,
                    counters.queued,
                    counters.rejected,
                    GetWaitReason(role, counters)
                );
                roles.Add(statistics);
            }
            return new JobComputeStatistics(
                capacity,
                m_state.Value.inUse,
                m_state.Value.peak,
                queued,
                rejected,
                m_state.Value.isPlaying,
                roles.AsReadOnly()
            );
        }
    }

    internal void Reject(
        string role,
        long count
    ) {
        lock (sync)
        {
            RoleState counters = m_roles[role];
            counters.rejected += count;
            m_roles[role] = counters;
        }
    }

    internal ValueTask<int> AcquireAsync(
        string role,
        int limit,
        int maxPending,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();

        lock (sync)
        {
            if (!m_roles.TryGetValue(role, out RoleState counters))
            {
                if (m_roles.Count == MAX_ROLES)
                {
                    throw new InvalidOperationException($"Cannot register more than {MAX_ROLES} compute roles.");
                }
                counters.limit = limit;
            }
            else if (counters.limit != limit)
            {
                throw new InvalidOperationException($"The compute role '{role}' already has a different limit.");
            }

            if (counters.queued >= maxPending)
            {
                Reject(role, 1);
                throw new InvalidOperationException($"The compute queue for '{role}' is full.");
            }

            int quota = GetQuota(role, limit);
            if (m_pending.Count == 0 && CanGrant(counters, quota))
            {
                Grant(role, counters, quota);
                return ValueTask.FromResult(quota);
            }

            counters.queued++;
            m_roles[role] = counters;
            var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            return WaitAsync(m_pending.AddLast((role, completion)), cancellationToken);
        }
    }

    internal int ReserveHelpers(int requested)
    {
        lock (sync)
        {
            if (m_pending.Count > 0) return 0;

            int count = Math.Min(requested, available);
            if (count <= 0) return 0;

            Grant(BACKGROUND, m_roles[BACKGROUND], count);
            return count;
        }
    }

    internal void Release(
        string role,
        int quota
    ) {
        lock (sync)
        {
            RoleState counters = m_roles[role];
            counters.inUse -= quota;
            m_roles[role] = counters;
            m_state.Value.inUse -= quota;
            Dispatch();
        }
    }

    // The frame queue holds the dispatch monitor throughout these operations.
    internal void QueueFrame()
    {
        RoleState frame = m_roles[FRAME];
        frame.queued++;
        m_roles[FRAME] = frame;
    }

    internal void HelpFrame()
    {
        RoleState frame = m_roles[FRAME];
        frame.queued--;
        m_roles[FRAME] = frame;
        if (frame.queued == 0) Dispatch();
    }

    internal bool TryStartFrame()
    {
        RoleState frame = m_roles[FRAME];
        bool reserved = backgroundCapacity < capacity && frame.inUse == 0;
        if (m_state.Value.inUse >= capacity) return false;
        if (!reserved && m_pending.Count > 0 && !m_state.Value.frameTurn) return false;

        frame.queued--;
        Grant(FRAME, frame, 1);
        Dispatch();
        return true;
    }

    internal void WaitForFrameCapacity()
    {
        m_state.Value.frameWaiters++;
        try
        {
            Monitor.Wait(sync);
        }
        finally
        {
            m_state.Value.frameWaiters--;
        }
    }

    private int backgroundCapacity => m_state.Value.isPlaying ? Math.Max(1, capacity - 1) : capacity;

    private int available
    {
        get
        {
            RoleState frame = m_roles[FRAME];
            int free = capacity - m_state.Value.inUse;
            if (m_state.Value.frameTurn && m_state.Value.frameWaiters > 0 && frame.queued > 0) free--;

            return Math.Min(free, backgroundCapacity - (m_state.Value.inUse - frame.inUse));
        }
    }

    private string GetWaitReason(
        string role,
        RoleState counters
    ) {
        if (counters.queued == 0) return string.Empty;
        if (m_state.Value.inUse >= capacity) return "Compute capacity";
        if (role == FRAME) return m_state.Value.frameWaiters > 0 ? "Compute admission" : "Eligible frame worker";
        if (m_pending.First?.Value.role != role) return "Earlier request";
        if (m_state.Value.isPlaying && available == 0) return "Frame reservation";

        return "Waiting for full grant";
    }

    private int GetQuota(
        string role,
        int limit
    ) => role is BACKGROUND or IO ? 1 : Math.Min(limit, backgroundCapacity);

    private bool CanGrant(
        RoleState counters,
        int quota
    ) => quota <= available && quota <= counters.limit - counters.inUse;

    private void Grant(
        string role,
        RoleState counters,
        int quota
    ) {
        counters.inUse += quota;
        counters.peak = Math.Max(counters.peak, counters.inUse);
        m_roles[role] = counters;
        m_state.Value.inUse += quota;
        m_state.Value.peak = Math.Max(m_state.Value.peak, m_state.Value.inUse);
        m_state.Value.frameTurn = role != FRAME;
    }

    private async ValueTask<int> WaitAsync(
        LinkedListNode<ComputeRequest> node,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenRegistration registration = cancellationToken.Register(Cancel);
        return await node.Value.completion.Task.ConfigureAwait(false);

        void Cancel()
        {
            lock (sync)
            {
                if (node.List is null) return;

                m_pending.Remove(node);
                RoleState counters = m_roles[node.Value.role];
                counters.queued--;
                m_roles[node.Value.role] = counters;
                node.Value.completion.SetCanceled(cancellationToken);
                Dispatch();
            }
        }
    }

    private void Dispatch()
    {
        // A multi-unit child receives its full grant atomically. One ready worker may run between
        // async grants so neither continuous frame work nor a full background queue starves the other.
        while (m_pending.First is { } node)
        {
            (string role, TaskCompletionSource<int> completion) = node.Value;
            RoleState counters = m_roles[role];
            int quota = GetQuota(role, counters.limit);
            if (!CanGrant(counters, quota)) break;

            m_pending.RemoveFirst();
            counters.queued--;
            Grant(role, counters, quota);
            completion.SetResult(quota);
        }
        if (m_state.Value.frameWaiters > 0 && m_state.Value.inUse < capacity) Monitor.PulseAll(sync);
    }
}
