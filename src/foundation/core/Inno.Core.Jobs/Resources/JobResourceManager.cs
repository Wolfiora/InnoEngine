using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Owns bounded work admission for the process lifetime across hosting and tool load contexts.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Jobs.Tests.JobResourceManagerTests"/>
/// </remarks>
public sealed partial class JobResourceManager : IBackgroundJobs, IDedicatedThreads, IParallelJobs
{
    private const string QUOTA_VARIABLE = "INNO_JOB_QUOTA";
    private const string ENTRY_KEY = "Entry";
    private const int MAX_PENDING = 4_096;

    private readonly Dictionary<string, object> m_state;
    private readonly JobLane m_background;
    private readonly JobLane m_io;
    private readonly JobLane m_shutdown;
    private readonly SemaphoreSlim m_compute;
    private readonly SemaphoreSlim m_dedicated;
    private readonly SemaphoreSlim m_processes;
    private readonly SemaphoreSlim m_launch;
    private readonly SemaphoreSlim m_pending;

    private JobResourceManager()
    {
        int processors = Environment.ProcessorCount;
        string? inherited = Environment.GetEnvironmentVariable(QUOTA_VARIABLE);
        if (inherited is not null)
        {
            int limit = int.Parse(inherited, CultureInfo.InvariantCulture);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            processors = Math.Min(processors, limit);
        }

        this.computeCapacity = Math.Clamp(processors - 1, 1, 64);
        this.processCapacity = inherited is null ? Math.Max(4, computeCapacity) : Math.Min(processors, 64);
        lock (AppDomain.CurrentDomain)
        {
            m_state = (Dictionary<string, object>?)AppContext.GetData(JobAdmissionManager.KEY) ?? JobAdmissionManager.Acquire().state;
        }

        m_compute = GetGate("Compute", computeCapacity);
        m_background = new JobLane(GetGate("Background", MAX_PENDING), m_compute);
        m_io = new JobLane(GetGate("IO", MAX_PENDING), m_compute);
        m_shutdown = new JobLane(GetGate("Retirement", MAX_PENDING), GetGate("Shutdown", 1));
        m_dedicated = GetGate("Dedicated", dedicatedCapacity);
        m_processes = GetGate("Processes", processCapacity);
        m_launch = GetGate("Launch", 1);
        m_pending = GetGate("Pending", MAX_PENDING);
    }

    /// <summary>
    /// Gets the resource owner backed by the process-wide admission gates.
    /// </summary>
    public static JobResourceManager instance { get; } = new();

    /// <summary>
    /// Gets the per-lane limit of queued, running and waiting operations.
    /// </summary>
    public int admissionCapacity => MAX_PENDING;

    /// <summary>
    /// Gets the maximum number of simultaneous background callbacks before asynchronous waits.
    /// </summary>
    public int computeCapacity { get; }

    /// <summary>
    /// Gets the admission limit for long-running threads with explicit join owners.
    /// </summary>
    public int dedicatedCapacity => 32;

    /// <summary>
    /// Gets the local quota shared by live child roles and tools.
    /// </summary>
    public int processCapacity { get; }

    /// <inheritdoc/>
    public Task<T> RunAsync<T>(
        Func<T> work,
        CancellationToken cancellationToken = default
    ) => m_background.SubmitAsync(work, cancellationToken);

    /// <summary>
    /// Schedules a synchronous callback within the shared background limit.
    /// </summary>
    /// <param name="work">
    /// The operation to execute once admitted.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission before the callback starts.
    /// </param>
    /// <returns>
    /// The callback completion, cancellation or failure.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The background queue is full.
    /// </exception>
    public Task RunAsync(
        Action work,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(work);

        return RunAsync(() =>
        {
            work();
            return true;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<T> RunIOAsync<T>(
        Func<Task<T>> work,
        CancellationToken cancellationToken = default
    ) => m_io.SubmitWaitAsync(work, cancellationToken);

    /// <summary>
    /// Starts an asynchronous callback without holding a compute permit during the wait.
    /// </summary>
    /// <param name="work">
    /// The asynchronous operation to observe through completion.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission before the callback starts.
    /// </param>
    /// <returns>
    /// The callback completion, cancellation or failure.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The asynchronous queue is full.
    /// </exception>
    public Task RunIOAsync(
        Func<Task> work,
        CancellationToken cancellationToken = default
    ) => m_io.SubmitWaitAsync(work, cancellationToken);

    /// <summary>
    /// Starts retirement work using capacity reserved independently of background and frame jobs.
    /// </summary>
    /// <param name="work">
    /// The owner's asynchronous retirement protocol.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission before retirement starts.
    /// </param>
    /// <returns>
    /// The observed retirement result.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The retirement queue is full.
    /// </exception>
    public Task RunShutdownAsync(
        Func<Task> work,
        CancellationToken cancellationToken = default
    ) => m_shutdown.SubmitWaitAsync(work, cancellationToken);

    /// <summary>
    /// Starts a dedicated worker with a caller-owned stop and join contract.
    /// </summary>
    /// <param name="name">
    /// The diagnostic thread name.
    /// </param>
    /// <param name="work">
    /// The worker loop stopped by the owner before disposal.
    /// </param>
    /// <returns>
    /// The lease retained until confirmed termination.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// All dedicated threads have been claimed.
    /// </exception>
    public DedicatedThreadLease StartThread(
        string name,
        ThreadStart work
    ) => StartThreadCore(name, work, null);

    /// <summary>
    /// Starts a single-threaded apartment worker when selected by Windows composition.
    /// </summary>
    /// <param name="name">
    /// The diagnostic thread name.
    /// </param>
    /// <param name="work">
    /// The apartment's entry point, owned through join.
    /// </param>
    /// <returns>
    /// A dedicated thread lease retaining its grant until join.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// All dedicated threads have been claimed.
    /// </exception>
    [SupportedOSPlatform("windows")]
    public DedicatedThreadLease StartStaThread(
        string name,
        ThreadStart work
    ) => StartThreadCore(name, work, static thread => thread.SetApartmentState(ApartmentState.STA));

    IDedicatedThreadLease IDedicatedThreads.StartThread(
        string name,
        ThreadStart work
    ) => StartThread(name, work);

    private DedicatedThreadLease StartThreadCore(
        string name,
        ThreadStart work,
        Action<Thread>? configure
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(work);
        if (!m_dedicated.Wait(0))
        {
            throw new InvalidOperationException($"Cannot grant a dedicated thread to '{name}'.");
        }

        try
        {
            return new DedicatedThreadLease(name, work, configure, m_dedicated);
        }
        catch
        {
            m_dedicated.Release();
            throw;
        }
    }

    private SemaphoreSlim GetGate(
        string name,
        int capacity
    ) {
        lock (m_state)
        {
            if (m_state.TryGetValue(name, out object? gate)) return (SemaphoreSlim)gate;

            var created = new SemaphoreSlim(capacity, capacity);
            m_state.Add(name, created);
            return created;
        }
    }
}
