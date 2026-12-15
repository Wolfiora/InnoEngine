using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Inno.Core.Execution;
using Inno.Core.Jobs;
using Inno.Extensibility.Modules;

namespace Inno.Core.Logging;

/// <summary>
/// Owns one host's bounded log queue, filtering policy, and sink collection.
/// </summary>
public sealed class LogRouter : IDisposable
{
    private const string DEFAULT_CATEGORY = "Unknown";
    private readonly AssemblyClassifier m_classifier = new();
    private readonly List<ILogSink> m_sinks = [];
    private readonly Lock m_sinksLock = new();
    private readonly ConcurrentQueue<WorkItem> m_queue = new();
    private readonly object m_queueSync = new();
    private readonly object m_inlineDeliverySync = new();
    private readonly object m_disposalSync = new();
    private readonly int m_queueCapacity;
    private readonly int m_drainBudget;
    private readonly SemaphoreSlim m_signal = new(0);
    private readonly IDedicatedThreadLease? m_worker;
    private readonly Inno.Core.Execution.CollectibleObservers<Action<ILogSink, Exception>> m_sinkFailed = new();
    private volatile bool m_running = true;
    private volatile LogLevel m_minimumLevel = LogLevel.Debug;
    private volatile bool m_disposed;
    private int m_deliveryThreadID;
    private ILogSink[] m_sinkSnapshot = [];

    /// <summary>
    /// Creates an isolated logging router with an explicit delivery policy.
    /// </summary>
    /// <param name="queueCapacity">
    /// Maximum pending entries and flush barriers before explicit rejection.
    /// </param>
    /// <param name="drainBudget">
    /// Maximum work items delivered using one sink snapshot.
    /// </param>
    /// <param name="deliveryMode">
    /// Selects worker or inline delivery independently of the platform.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A capacity or budget is not positive, or the delivery policy is not a defined mode.
    /// </exception>
    public LogRouter(
        int queueCapacity = 65_536,
        int drainBudget = 4096,
        LogDeliveryMode deliveryMode = LogDeliveryMode.Background
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(queueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(drainBudget);
        if (!Enum.IsDefined(deliveryMode))
        {
            throw new ArgumentOutOfRangeException(nameof(deliveryMode));
        }
        m_queueCapacity = queueCapacity;
        m_drainBudget = drainBudget;
        if (deliveryMode == LogDeliveryMode.Background)
        {
            IDedicatedThreads threads = JobResourceManager.instance;
            m_worker = threads.StartThread($"Inno.LogRouter.{Guid.NewGuid():N}", ProcessQueue);
        }
    }

    /// <summary>
    /// Occurs after a failing sink has been quarantined from this router.
    /// </summary>
    /// <remarks>
    /// Quarantine removes the sink from delivery but does not dispose it. The host must retain
    /// responsibility for safely releasing a removed sink. Observers run within delivery and
    /// must not flush or dispose this router from their callback.
    /// </remarks>
    public event Action<ILogSink, Exception>? sinkFailed
    {
        add
        {
            lock (m_sinksLock)
            {
                ObjectDisposedException.ThrowIf(m_disposed, this);
                m_sinkFailed.Add(value);
            }
        }
        remove
        {
            lock (m_sinksLock)
            {
                m_sinkFailed.Remove(value);
            }
        }
    }

    /// <summary>
    /// Binds this router to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out scope owned by the caller.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    public IDisposable EnterScope()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return ExecutionBindingManager.instance.Enter<BindingKey, LogRouter>(this);
    }

    /// <summary>
    /// Registers a sink to receive future entries from this router.
    /// </summary>
    /// <param name="sink">
    /// The sink to register exactly once.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sink"/> is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// This sink is already registered with the router.
    /// </exception>
    public void RegisterSink(ILogSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        lock (m_sinksLock)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_sinks.Contains(sink))
            {
                throw new InvalidOperationException("The log sink is already registered.");
            }
            m_sinks.Add(sink);
            Volatile.Write(ref m_sinkSnapshot, m_sinks.ToArray());
        }
    }

    /// <summary>
    /// Removes a sink from subsequent delivery snapshots without disposing it.
    /// </summary>
    /// <param name="sink">
    /// The sink to remove when registered.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sink"/> is null.
    /// </exception>
    /// <remarks>
    /// An in-flight batch may still borrow the previous snapshot. This operation does not wait
    /// for its callbacks; the host must coordinate quiescence before releasing sink resources.
    /// Router disposal releases only sinks that remain registered.
    /// </remarks>
    public void UnregisterSink(ILogSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (m_sinksLock)
        {
            if (m_sinks.Remove(sink))
            {
                Volatile.Write(ref m_sinkSnapshot, m_sinks.ToArray());
            }
        }
    }

    /// <summary>
    /// Sets the lowest severity accepted by this router.
    /// </summary>
    /// <param name="level">
    /// The minimum dispatched severity.
    /// </param>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    public void SetMinimumLevel(LogLevel level)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_minimumLevel = level;
    }

    /// <summary>
    /// Creates a category-bound logger for one engine service or extension type.
    /// </summary>
    /// <typeparam name="TOwner">
    /// The type whose assembly ownership and category identify emitted entries.
    /// </typeparam>
    /// <returns>
    /// A stateless logger bound to this router and the supplied owner type.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    public Logger CreateLogger<TOwner>()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        Type ownerType = typeof(TOwner);
        return new Logger(
            this,
            m_classifier.GetDomain(ownerType.Assembly),
            m_classifier.GetScope(ownerType.Assembly),
            ownerType.Name
        );
    }

    /// <summary>
    /// Queues an immutable entry under the configured worker or inline delivery policy.
    /// </summary>
    /// <param name="entry">
    /// The entry to dispatch when it satisfies the current severity policy.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The bounded queue is full and the producer must apply backpressure.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    public void Dispatch(LogEntry entry)
    {
        if (!TryDispatch(entry))
        {
            throw new InvalidOperationException("The log queue is full; the producer must apply backpressure.");
        }
    }

    /// <summary>
    /// Attempts to queue an immutable entry, draining it inline when the host has no logging worker.
    /// </summary>
    /// <param name="entry">
    /// The message to accept under the current severity policy.
    /// </param>
    /// <returns>
    /// True when accepted or filtered by policy; false when bounded queue capacity is exhausted.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// The router has stopped accepting work.
    /// </exception>
    /// <remarks>
    /// Inline callers serialize delivery. Entries written by a sink callback are queued until
    /// every sink has received the current entry, without recursively invoking callbacks.
    /// </remarks>
    public bool TryDispatch(LogEntry entry)
    {
        lock (m_queueSync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (!IsEnabled(entry.level))
            {
                return true;
            }
            if (m_queue.Count >= m_queueCapacity)
            {
                return false;
            }
            Enqueue(WorkItem.ForEntry(entry));
        }
        if (m_worker is null)
        {
            DrainInline();
        }
        return true;
    }

    /// <summary>
    /// Blocks until every entry enqueued before this call has reached the current sink snapshot.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A delivery callback attempts to wait for its own completion, or the queue cannot accept a flush barrier.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this router has been disposed.
    /// </exception>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        EnsureOutsideDelivery("flush");
        using var completion = new ManualResetEventSlim(initialState: false);
        lock (m_queueSync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_queue.Count >= m_queueCapacity)
            {
                throw new InvalidOperationException("The log queue is full; retry the flush after the worker drains pending entries.");
            }
            Enqueue(WorkItem.ForBarrier(completion));
        }
        if (m_worker is null)
        {
            DrainInline();
        }
        completion.Wait();
    }

    /// <summary>
    /// Drains pending entries, stops the worker, and disposes every sink still owned by this router.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A delivery callback attempts to dispose its own router.
    /// </exception>
    /// <exception cref="AggregateException">
    /// One or more owned sinks fail to dispose after pending entries have drained.
    /// </exception>
    public void Dispose()
    {
        EnsureOutsideDelivery("dispose");
        lock (m_disposalSync)
        {
            DisposeCore();
        }
    }

    internal static LogRouter current
    {
        get
        {
            LogRouter router = ExecutionBindingManager.instance.Resolve<BindingKey, LogRouter>();
            if (router.m_disposed)
            {
                throw new ObjectDisposedException(nameof(LogRouter));
            }
            return router;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsEnabled(LogLevel level) => level >= m_minimumLevel;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void Write(
        LogLevel level,
        string message,
        IReadOnlyList<object?>? arguments,
        string filePath,
        int lineNumber
    ) {
        if (!IsEnabled(level))
        {
            return;
        }

        string category = GetCategory(filePath);
        string rendered = arguments is null || arguments.Count == 0
                          ? message
                          : string.Format(message, arguments.ToArray());
        Dispatch(
            new LogEntry(
                level,
                null,
                null,
                category,
                rendered,
                string.IsNullOrWhiteSpace(filePath) ? DEFAULT_CATEGORY : filePath,
                lineNumber,
                new StackTrace(2, true).ToString(),
                LogSessionContext.current
            )
        );
    }

    private void DisposeCore()
    {
        lock (m_queueSync)
        {
            if (m_disposed)
            {
                return;
            }
            m_disposed = true;
            m_running = false;
            m_signal.Release();
        }
        m_worker?.Join(Timeout.InfiniteTimeSpan);
        if (m_worker is null)
        {
            DrainInline();
        }
        ILogSink[] sinks;
        lock (m_sinksLock)
        {
            sinks = m_sinks.ToArray();
            m_sinks.Clear();
            Volatile.Write(ref m_sinkSnapshot, []);
            m_sinkFailed.Clear();
        }
        List<Exception>? failures = null;
        for (int index = 0; index < sinks.Length; index++)
        {
            if (sinks[index] is not IDisposable disposable)
            {
                continue;
            }
            try
            {
                disposable.Dispose();
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        m_signal.Dispose();
        if (failures is not null)
        {
            throw new AggregateException("One or more log sinks failed to dispose.", failures);
        }
    }

    private void ProcessQueue()
    {
        Volatile.Write(ref m_deliveryThreadID, Environment.CurrentManagedThreadId);
        try
        {
            while (true)
            {
                m_signal.Wait();
                DrainQueue();
                if (!m_running && m_queue.IsEmpty)
                {
                    return;
                }
            }
        }
        finally
        {
            Volatile.Write(ref m_deliveryThreadID, 0);
        }
    }

    private void DrainInline()
    {
        lock (m_inlineDeliverySync)
        {
            if (m_deliveryThreadID != 0)
            {
                return;
            }
            Volatile.Write(ref m_deliveryThreadID, Environment.CurrentManagedThreadId);
            try
            {
                while (!m_queue.IsEmpty)
                {
                    DrainQueue();
                }
            }
            finally
            {
                Volatile.Write(ref m_deliveryThreadID, 0);
            }
        }
    }

    private void EnsureOutsideDelivery(string operation)
    {
        if (Volatile.Read(ref m_deliveryThreadID) == Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException($"A log delivery callback cannot {operation} its own router.");
        }
    }

    private void Enqueue(WorkItem item)
    {
        m_queue.Enqueue(item);
        if (m_worker is not null)
        {
            m_signal.Release();
        }
    }

    private void DrainQueue()
    {
        ILogSink[] sinks = Volatile.Read(ref m_sinkSnapshot);
        HashSet<ILogSink>? quarantined = null;
        int remaining = m_drainBudget;
        while (remaining-- > 0 && m_queue.TryDequeue(out WorkItem item))
        {
            if (item.completion is ManualResetEventSlim completion)
            {
                completion.Set();
                continue;
            }
            for (int index = 0; index < sinks.Length; index++)
            {
                if (quarantined?.Contains(sinks[index]) == true)
                {
                    continue;
                }
                try
                {
                    sinks[index].Receive(item.entry);
                }
                catch (Exception exception)
                {
                    (quarantined ??= []).Add(sinks[index]);
                    lock (m_sinksLock)
                    {
                        m_sinks.Remove(sinks[index]);
                        Volatile.Write(ref m_sinkSnapshot, m_sinks.ToArray());
                    }
                    ReportSinkFailure(sinks[index], exception);
                }
            }
        }
    }

    private void ReportSinkFailure(
        ILogSink sink,
        Exception exception
    ) {
        Action<ILogSink, Exception>? handlers = m_sinkFailed.snapshot;
        if (handlers is null)
        {
            ReportFailureToConsole($"Log sink '{sink.GetType().FullName}' failed and was quarantined: {exception}");
            return;
        }
        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<ILogSink, Exception>)handler)(sink, exception);
            }
            catch (Exception observerFailure)
            {
                ReportFailureToConsole(
                    $"Log sink failure observer '{handler.Method.DeclaringType?.FullName}' failed: {observerFailure}"
                );
            }
        }
    }

    private static string GetCategory(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return DEFAULT_CATEGORY;
        }

        // Compiler source paths belong to the authoring host, which can differ from the runtime host.
        int fileNameStart = Math.Max(filePath.LastIndexOf('/'), filePath.LastIndexOf('\\')) + 1;
        return Path.GetFileNameWithoutExtension(filePath.AsSpan(fileNameStart)).ToString();
    }

    private static void ReportFailureToConsole(string message)
    {
        try
        {
            Console.Error.WriteLine(message);
        }
        catch (Exception)
        {
            // A failed secondary reporting channel must not terminate delivery to healthy sinks.
        }
    }

    private readonly record struct WorkItem(
        LogEntry entry,
        ManualResetEventSlim? completion
    ) {
        internal static WorkItem ForEntry(LogEntry entry) => new(entry, null);

        internal static WorkItem ForBarrier(ManualResetEventSlim completion) => new(default, completion);
    }

    private sealed class BindingKey;
}
