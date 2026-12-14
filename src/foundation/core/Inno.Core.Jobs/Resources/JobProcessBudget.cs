using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ProcessGrant = (int quota, string executable, int? processID, object? group);
using ProcessRequest = (
    object identity,
    string executable,
    int minimum,
    int maximum,
    System.Threading.CancellationToken cancellation,
    System.Threading.Tasks.TaskCompletionSource<int> completion
);

namespace Inno.Core.Jobs;

internal sealed class JobProcessBudget
{
    private readonly Dictionary<object, ProcessGrant> m_grants;
    private readonly LinkedList<ProcessRequest> m_requests;
    private readonly AsyncLocal<object[]?> m_retained;
    private readonly int m_capacity;

    internal JobProcessBudget(
        Dictionary<string, object> state,
        int capacity
    ) {
        m_capacity = capacity;
        lock (state)
        {
            if (state.TryGetValue("ProcessGrants", out object? grants))
            {
                m_grants = (Dictionary<object, ProcessGrant>)grants;
                m_requests = (LinkedList<ProcessRequest>)state["ProcessRequests"];
                m_retained = (AsyncLocal<object[]?>)state["ProcessRetention"];
                return;
            }

            m_grants = [];
            m_requests = [];
            m_retained = new AsyncLocal<object[]?>();
            state.Add("ProcessGrants", m_grants);
            state.Add("ProcessRequests", m_requests);
            state.Add("ProcessRetention", m_retained);
        }
    }

    internal IDisposable Retain(object holder) => EnterRetention([.. m_retained.Value ?? [], holder]);

    internal Func<Task<T>> CarryRetention<T>(Func<Task<T>> work)
    {
        object[]? retained = m_retained.Value;
        return retained is null ? work : InvokeAsync;

        async Task<T> InvokeAsync()
        {
            using IDisposable retention = EnterRetention(retained);
            return await work().ConfigureAwait(false);
        }
    }

    internal async Task<int> AcquireAsync(
        object identity,
        string executable,
        int minimum,
        int maximum,
        bool wait,
        object? group,
        CancellationToken cancellationToken
    ) {
        LinkedListNode<ProcessRequest> node;
        lock (m_grants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int available = GetAvailable();
            if (m_requests.Count == 0 && minimum <= available)
            {
                int quota = Math.Min(maximum, available);
                m_grants.Add(identity, (quota, executable, null, group));
                return quota;
            }

            int retained = GetRetainedQuota();
            if (!wait || minimum > m_capacity - retained
                || m_requests.Any(request => !request.cancellation.IsCancellationRequested && request.minimum > m_capacity - retained)
            ) {
                throw Unavailable(executable, minimum, available);
            }

            var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            node = m_requests.AddLast((identity, executable, minimum, maximum, cancellationToken, completion));
        }

        using CancellationTokenRegistration registration = cancellationToken.UnsafeRegister(_ => Cancel(node), null);
        return await node.Value.completion.Task.ConfigureAwait(false);
    }

    internal void Attach(
        object identity,
        int processID
    ) {
        lock (m_grants)
        {
            ProcessGrant grant = m_grants[identity];
            m_grants[identity] = (grant.quota, grant.executable, processID, grant.group);
        }
    }

    internal void Release(object identity)
    {
        lock (m_grants)
        {
            if (m_grants.Remove(identity)) Dispatch();
        }
    }

    private int GetAvailable() => m_capacity - m_grants.Values.Sum(static grant => grant.quota);

    private int GetRetainedQuota()
    {
        object[]? retained = m_retained.Value;
        return retained is null ? 0 : m_grants.Values.Sum(
            grant => retained.Any(holder => ReferenceEquals(grant.group, holder)) ? grant.quota : 0
        );
    }

    private IDisposable EnterRetention(object[]? retained)
    {
        object[]? previous = m_retained.Value;
        m_retained.Value = retained;
        return new Retention(m_retained, previous);
    }

    private InvalidOperationException Unavailable(
        string executable,
        int requested,
        int available
    ) {
        string holders = string.Join(
            ", ",
            m_grants.Values.Select(
                static grant => $"'{grant.executable}' (PID {grant.processID?.ToString() ?? "starting"}, {grant.quota} units)"
            )
        );
        return new InvalidOperationException(
            $"Cannot admit '{executable}': requested {requested}, available {available}, capacity {m_capacity}; "
            + $"holders: {(holders.Length == 0 ? "none" : holders)}; queued: {m_requests.Count}."
        );
    }

    private void Cancel(LinkedListNode<ProcessRequest> node)
    {
        lock (m_grants)
        {
            if (node.List is null) return;
            m_requests.Remove(node);
            node.Value.completion.TrySetCanceled(node.Value.cancellation);
            Dispatch();
        }
    }

    private void Dispatch()
    {
        int available = GetAvailable();
        while (m_requests.First is { } node)
        {
            ProcessRequest request = node.Value;
            if (request.cancellation.IsCancellationRequested)
            {
                m_requests.RemoveFirst();
                request.completion.TrySetCanceled(request.cancellation);
                continue;
            }
            if (request.minimum > available) return;

            int quota = Math.Min(request.maximum, available);
            available -= quota;
            m_requests.RemoveFirst();
            m_grants.Add(request.identity, (quota, request.executable, null, null));
            request.completion.SetResult(quota);
        }
    }

    private sealed class Retention(
        AsyncLocal<object[]?> retained,
        object[]? previous
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose() => retained.Value = previous;
    }
}
