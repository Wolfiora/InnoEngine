using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Submits work against the process admission limits from one application or tool load context.
/// </summary>
/// <remarks>
/// Independent clients share the process limits through a framework-owned admission table.
/// The derived <see cref="JobResourceManager"/> additionally owns process policy and entry admission.
/// Other derived clients must use these same limits and leave shutdown to the current entry.
/// </remarks>
public partial class JobResourceClient : IBackgroundJobs, IDedicatedThreads, IParallelJobs
{
    /// <summary>
    /// Identifies the active application entry in the process admission table.
    /// </summary>
    private protected const string ENTRY_KEY = "Entry";

    private const int MAX_PENDING = 4_096;

    /// <summary>
    /// Shares the framework-owned admission gates across tool load contexts.
    /// </summary>
    private protected readonly Dictionary<string, object> m_state;

    private readonly JobLane m_background;
    private readonly JobLane m_io;
    private readonly JobLane m_shutdown;
    private readonly JobComputeBudget m_compute;
    private readonly SemaphoreSlim m_dedicated;
    private readonly JobProcessBudget m_processes;
    private readonly SemaphoreSlim m_pending;

    /// <summary>
    /// Connects to the process admission limits without acquiring the application entry.
    /// </summary>
    public JobResourceClient()
        : this(JobAdmissionManager.Connect()) {}

    /// <summary>
    /// Connects the process owner to its validated admission table.
    /// </summary>
    /// <param name="state">
    /// The table registered by the admission manager.
    /// </param>
    private protected JobResourceClient(Dictionary<string, object> state)
    {
        m_state = state;
        (int maximum, int automatic, int processes) = ((int, int, int))state[JobAdmissionManager.CAPACITY];
        this.maximumComputeCapacity = maximum;
        this.automaticComputeCapacity = automatic;
        this.processCapacity = processes;
        m_compute = new JobComputeBudget(m_state, automaticComputeCapacity);
        m_background = new JobLane(GetGate("Background", MAX_PENDING), JobComputeBudget.BACKGROUND, m_compute);
        m_io = new JobLane(GetGate("IO", MAX_PENDING), JobComputeBudget.IO, m_compute);
        m_shutdown = new JobLane(GetGate("Retirement", MAX_PENDING), GetGate("Shutdown", 1));
        m_dedicated = GetGate("Dedicated", dedicatedCapacity);
        m_processes = new JobProcessBudget(m_state, processCapacity);
        m_pending = GetGate("Pending", MAX_PENDING);
    }

    /// <summary>
    /// Gets the per-lane limit of queued, running and waiting operations.
    /// </summary>
    public int admissionCapacity => MAX_PENDING;

    /// <summary>
    /// Gets the processor limit after applying inherited quota and the engine worker ceiling.
    /// </summary>
    public int maximumComputeCapacity { get; }

    /// <summary>
    /// Gets the compute allowance detected at startup before any host preference is applied.
    /// </summary>
    public int automaticComputeCapacity { get; }

    /// <summary>
    /// Gets the shared capacity for frame workers, background dispatch and active child computation.
    /// </summary>
    public int computeCapacity => m_compute.capacity;

    /// <summary>
    /// Gets the admission limit for long-running threads with explicit join owners.
    /// </summary>
    public int dedicatedCapacity => 32;

    /// <summary>
    /// Gets the local quota shared by live child roles and tools.
    /// </summary>
    public int processCapacity { get; }

    /// <summary>
    /// Captures current grant usage, wait reasons and lifetime peaks without retaining callbacks.
    /// </summary>
    /// <returns>
    /// A consistent snapshot of the shared allowance and each participating role.
    /// </returns>
    public JobComputeStatistics GetComputeStatistics() => m_compute.GetStatistics();

    /// <summary>
    /// Acquires a bounded grant for one active exchange with a resident child.
    /// </summary>
    /// <param name="role">
    /// A stable process-wide protocol name distinct from Frame, Background and IO.
    /// </param>
    /// <param name="maximumQuota">
    /// The role's fixed positive ceiling within the child process capacity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels a queued request before admission.
    /// </param>
    /// <returns>
    /// An owned lease. Launch the child with its granted quota and release after reply or confirmed exit.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The name is empty or reserved, or the quota is outside the process limit.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The role limit conflicts with an earlier declaration, or a role or queue limit was reached.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The request was canceled before admission.
    /// </exception>
    public async ValueTask<ProcessComputeLease> AcquireProcessComputeAsync(
        string role,
        int maximumQuota,
        CancellationToken cancellationToken = default
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        if (role is JobComputeBudget.FRAME or JobComputeBudget.BACKGROUND or JobComputeBudget.IO)
        {
            throw new ArgumentException($"The role '{role}' is reserved for Jobs.", nameof(role));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumQuota);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumQuota, processCapacity);

        int quota = await m_compute.AcquireAsync(role, maximumQuota, MAX_PENDING, cancellationToken).ConfigureAwait(false);
        return new ProcessComputeLease(m_compute, role, quota);
    }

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
    ) {
        ArgumentNullException.ThrowIfNull(work);
        return m_io.SubmitWaitAsync(m_processes.CarryRetention(work), cancellationToken);
    }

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
    ) {
        ArgumentNullException.ThrowIfNull(work);
        return RunIOAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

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

    internal JobComputeBudget compute => m_compute;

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
