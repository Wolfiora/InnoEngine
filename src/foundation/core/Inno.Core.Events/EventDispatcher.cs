using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Inno.Core.Events;

/// <summary>
/// Thread-safe event dispatcher that owns a set of <see cref="EventHub"/> instances
/// and routes events to hubs in descending <see cref="EventHub.order"/>.
/// </summary>
public sealed class EventDispatcher : IDisposable
{
    private readonly ConcurrentQueue<Event> m_queue = new();
    private readonly Lock m_hubsGate = new();
    private readonly int m_queueCapacity;
    private readonly int m_flushBudget;
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Event>> m_dispatched = new();
    private EventHub[] m_hubsSnapshot = [];
    private long m_nextHubSequence;
    private int m_pendingCount;
    private volatile bool m_disposed;

    /// <summary>
    /// Creates a dispatcher with bounded pending work and a finite per-flush budget.
    /// </summary>
    /// <param name="queueCapacity">
    /// Maximum pending events; producers must handle explicit rejection.
    /// </param>
    /// <param name="flushBudget">
    /// Maximum events dispatched by one flush, excluding events enqueued during that flush.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A budget is not positive.
    /// </exception>
    public EventDispatcher(
        int queueCapacity = 65_536,
        int flushBudget = 4096
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(queueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(flushBudget);
        m_queueCapacity = queueCapacity;
        m_flushBudget = flushBudget;
    }

    /// <summary>
    /// Gets the number of pending events, including producer reservations.
    /// </summary>
    public int pendingCount => Volatile.Read(ref m_pendingCount);

    /// <summary>
    /// Observes an event after its ordered hub dispatch has completed, including globally consumed events.
    /// </summary>
    /// <remarks>
    /// Observers run synchronously on the dispatching thread and do not participate in consumption.
    /// They must not change consumption or call HandleInHub. Observer failures propagate to the caller.
    /// Owners must unsubscribe before retiring their callbacks or extensions.
    /// </remarks>
    public event Action<Event>? dispatched
    {
        add
        {
            lock (m_hubsGate)
            {
                ObjectDisposedException.ThrowIf(m_disposed, this);
                m_dispatched.Add(value);
            }
        }
        remove
        {
            lock (m_hubsGate)
            {
                m_dispatched.Remove(value);
            }
        }
    }

    /// <summary>
    /// Creates a new hub attached to this dispatcher.
    /// </summary>
    /// <param name="order">
    /// Hub dispatch order. Higher values run earlier.
    /// </param>
    /// <returns>
    /// The created valid hub.
    /// </returns>
    public EventHub CreateHub(int order = 0)
    {
        lock (m_hubsGate)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            var hub = new EventHub(this, order, m_nextHubSequence++);
            List<EventHub> hubs = [..m_hubsSnapshot, hub];
            SortHubs(hubs);
            Volatile.Write(ref m_hubsSnapshot, [..hubs]);
            return hub;
        }
    }

    /// <summary>
    /// Enqueues an event for later processing via <see cref="Flush"/>.
    /// </summary>
    /// <param name="e">
    /// The event instance to enqueue.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The queue is full; the event was not accepted.
    /// </exception>
    public void Enqueue(Event e)
    {
        if (!TryEnqueue(e))
        {
            throw new InvalidOperationException("The event queue is full; the producer must defer or reject this operation explicitly.");
        }
    }

    /// <summary>
    /// Attempts to enqueue without silently dropping a critical event on overload.
    /// </summary>
    /// <param name="e">
    /// The event whose ownership transfers only on success.
    /// </param>
    /// <returns>
    /// False when capacity is exhausted; the caller retains the event.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The event is null.
    /// </exception>
    public bool TryEnqueue(Event e)
    {
        ArgumentNullException.ThrowIfNull(e);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Interlocked.Increment(ref m_pendingCount) > m_queueCapacity)
        {
            Interlocked.Decrement(ref m_pendingCount);
            return false;
        }
        m_queue.Enqueue(e);
        if (m_disposed)
        {
            DiscardPending();
            throw new ObjectDisposedException(nameof(EventDispatcher));
        }
        return true;
    }

    /// <summary>
    /// Dispatches a bounded prefix of pending events; recursively enqueued work waits for a later flush.
    /// </summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        int remaining = Math.Min(m_queue.Count, m_flushBudget);
        while (remaining-- > 0 && m_queue.TryDequeue(out Event? e))
        {
            Interlocked.Decrement(ref m_pendingCount);
            Emit(e);
        }
    }

    /// <summary>
    /// Releases queued references at a quiescent owner safe point without invoking retired handlers.
    /// </summary>
    /// <returns>
    /// The number of pending events discarded by the owner.
    /// </returns>
    public int DiscardPending()
    {
        int count = 0;
        while (m_queue.TryDequeue(out _))
        {
            Interlocked.Decrement(ref m_pendingCount);
            count++;
        }
        return count;
    }

    /// <summary>
    /// Immediately dispatches an event to all valid hubs in priority order.
    /// </summary>
    /// <param name="e">
    /// The event instance to dispatch.
    /// </param>
    /// <remarks>
    /// Hub dispatch stops when the event is marked globally handled. Completion observers are still notified.
    /// A failed hub propagates its exception without reporting successful completion.
    /// </remarks>
    public void Emit(Event e)
    {
        ArgumentNullException.ThrowIfNull(e);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!e.isGlobalHandled)
        {
            EventHub[] hubs = Volatile.Read(ref m_hubsSnapshot);
            for (int i = 0; i < hubs.Length; i++)
            {
                EventHub hub = hubs[i];
                if (!hub.isValid)
                {
                    continue;
                }

                hub.Dispatch(e);
                if (e.isGlobalHandled)
                {
                    break;
                }
            }
        }
        m_dispatched.snapshot?.Invoke(e);
    }

    /// <summary>
    /// Stops event admission, detaches all subscriptions and discards pending events.
    /// </summary>
    /// <remarks>
    /// The lifetime owner must quiesce active callbacks before releasing their resources.
    /// </remarks>
    public void Dispose()
    {
        EventHub[] hubs;
        lock (m_hubsGate)
        {
            if (m_disposed) return;
            m_disposed = true;
            hubs = m_hubsSnapshot;
            Volatile.Write(ref m_hubsSnapshot, []);
            m_dispatched.Clear();
        }
        foreach (EventHub hub in hubs)
        {
            hub.Dispose();
        }
        DiscardPending();
    }

    internal void RemoveHub(EventHub hub)
    {
        lock (m_hubsGate)
        {
            if (m_disposed) return;
            List<EventHub> hubs = [..m_hubsSnapshot];
            hubs.Remove(hub);
            SortHubs(hubs);
            Volatile.Write(ref m_hubsSnapshot, [..hubs]);
        }
    }

    internal void NotifyHubOrderChanged()
    {
        lock (m_hubsGate)
        {
            if (m_disposed) return;
            List<EventHub> hubs = [..m_hubsSnapshot];
            SortHubs(hubs);
            Volatile.Write(ref m_hubsSnapshot, [..hubs]);
        }
    }

    private static void SortHubs(List<EventHub> hubs)
        => hubs.Sort(static (
            a,
            b
        ) =>
        {
            int byOrder = b.order.CompareTo(a.order);
            if (byOrder != 0)
            {
                return byOrder;
            }

            return a.sequence.CompareTo(b.sequence);
        });
}
