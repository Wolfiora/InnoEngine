using System;

namespace Inno.Core.Jobs;

/// <summary>
/// Owns an isolated frame domain. Jobs and owner callbacks borrow the submitting execution slots.
/// Worker domains share a pool sized to the largest active worker request.
/// </summary>
public sealed class JobScheduler : IDisposable
{
    private readonly JobDomain m_domain;

    /// <summary>
    /// Creates a scheduler using the requested execution strategy.
    /// </summary>
    /// <param name="mode">
    /// The execution strategy owned by the scheduler.
    /// </param>
    /// <param name="options">
    /// Frame admission and main-thread queue limits for either strategy; worker count applies only to
    /// <see cref="JobExecutionMode.WorkerPool"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="mode"/> is not a defined execution strategy.
    /// </exception>
    public JobScheduler(
        JobExecutionMode mode,
        JobSchedulerOptions options = default
    ) {
        int workers = mode switch
        {
            JobExecutionMode.SingleThread => 0,
            JobExecutionMode.WorkerPool => options.ResolveWorkerCount(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown job execution mode.")
        };
        m_domain = new JobDomain(workers, options);
    }

    /// <summary>
    /// Gets the number of shared background workers eligible to execute this domain.
    /// </summary>
    public int workerCount => m_domain.workerCount;

    /// <summary>
    /// Gets detached admission and owner-thread queue measurements.
    /// </summary>
    public JobSchedulerStatistics statistics => m_domain.statistics;

    /// <summary>
    /// Opens a frame scheduling scope on the owner thread.
    /// </summary>
    public void BeginFrame() => m_domain.BeginFrame();

    /// <summary>
    /// Completes every frame job and closes the current frame scheduling scope.
    /// </summary>
    public void EndFrame() => m_domain.EndFrame();

    /// <summary>
    /// Schedules one parameterless job in the current frame.
    /// </summary>
    /// <param name="job">
    /// The operation to execute once its implicit empty dependency set is ready.
    /// </param>
    /// <returns>
    /// A generation-safe handle representing the scheduled operation.
    /// </returns>
    public JobHandle Schedule(Action job) => m_domain.Schedule(job);

    /// <summary>
    /// Schedules one stateful job after all supplied dependencies complete.
    /// </summary>
    /// <param name="job">
    /// The operation receiving <paramref name="state"/>.
    /// </param>
    /// <param name="state">
    /// Optional caller-owned state passed to the operation.
    /// </param>
    /// <param name="dependencies">
    /// Handles that must complete before the operation becomes runnable.
    /// </param>
    /// <returns>
    /// A generation-safe handle representing the scheduled operation.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A supplied handle is uninitialized.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A supplied handle belongs to another scheduler or a retired frame.
    /// </exception>
    public JobHandle Schedule(
        Action<object?> job,
        object? state,
        ReadOnlySpan<JobHandle> dependencies
    ) => m_domain.Schedule(job, state, dependencies);

    /// <summary>
    /// Creates one handle that completes after every supplied dependency.
    /// </summary>
    /// <param name="dependencies">
    /// Handles combined by the returned synchronization point.
    /// </param>
    /// <returns>
    /// A generation-safe combined handle.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A supplied handle is uninitialized.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A supplied handle belongs to another scheduler or a retired frame.
    /// </exception>
    public JobHandle CombineDependencies(ReadOnlySpan<JobHandle> dependencies) => m_domain.CombineDependencies(dependencies);

    /// <summary>
    /// Schedules a range as independent contiguous batches.
    /// </summary>
    /// <param name="length">
    /// The exclusive upper bound of the complete range.
    /// </param>
    /// <param name="batchSize">
    /// The maximum number of indices in one batch.
    /// </param>
    /// <param name="body">
    /// The callback receiving each batch's inclusive start and exclusive end.
    /// </param>
    /// <returns>
    /// A handle that completes after every batch.
    /// </returns>
    public JobHandle ParallelFor(
        int length,
        int batchSize,
        Action<int, int> body
    ) => m_domain.ParallelFor(length, batchSize, body);

    /// <summary>
    /// Blocks the calling thread until one scheduled operation completes.
    /// </summary>
    /// <param name="handle">
    /// The generation-safe operation handle to complete.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A supplied handle is uninitialized.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A supplied handle belongs to another scheduler or a retired frame.
    /// </exception>
    public void Complete(JobHandle handle) => m_domain.Complete(handle);

    /// <summary>
    /// Blocks the calling thread until every supplied operation completes.
    /// </summary>
    /// <param name="handles">
    /// The generation-safe operation handles to complete.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A supplied handle is uninitialized.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A supplied handle belongs to another scheduler or a retired frame.
    /// </exception>
    public void CompleteAll(ReadOnlySpan<JobHandle> handles) => m_domain.CompleteAll(handles);

    /// <summary>
    /// Enqueues an operation that must run on the scheduler owner thread.
    /// </summary>
    /// <param name="action">
    /// The owner-thread operation.
    /// </param>
    public void EnqueueMainThread(Action action) => m_domain.EnqueueMainThread(action);

    /// <summary>
    /// Attempts at most the configured drain budget from the current queue snapshot; reentrant posts wait for a later drain.
    /// </summary>
    public void DrainMainThreadQueue() => m_domain.DrainMainThreadQueue();

    /// <summary>
    /// Drains the frame and releases this domain. Workers still serving other schedulers remain available.
    /// </summary>
    public void Dispose() => m_domain.Dispose();
}
