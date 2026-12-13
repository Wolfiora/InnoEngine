using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Execution;

/// <summary>
/// Admits work whose lifetime is independent of frame completion.
/// </summary>
public interface IBackgroundJobs
{
    /// <summary>
    /// Schedules a synchronous operation within the shared compute limit.
    /// </summary>
    /// <typeparam name="T">
    /// The result transferred back to the owner.
    /// </typeparam>
    /// <param name="work">
    /// The operation to run after admission.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels queued work. Running callbacks own cooperative cancellation.
    /// </param>
    /// <returns>
    /// The operation result, cancellation or failure.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The bounded submission queue is full.
    /// </exception>
    Task<T> RunAsync<T>(
        Func<T> work,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Starts an asynchronous operation and releases compute capacity while awaiting its completion.
    /// </summary>
    /// <typeparam name="T">
    /// The result transferred back to the owner.
    /// </typeparam>
    /// <param name="work">
    /// The asynchronous callback. The owner retains its resources until completion.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels queued work. Running callbacks own cooperative cancellation.
    /// </param>
    /// <returns>
    /// The asynchronous result, cancellation or failure.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The bounded submission queue is full.
    /// </exception>
    Task<T> RunIOAsync<T>(
        Func<Task<T>> work,
        CancellationToken cancellationToken = default
    );
}
