using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

public sealed partial class JobResourceManager
{
    /// <inheritdoc/>
    public void ForEach<T>(
        IEnumerable<T> items,
        ParallelOptions options,
        Action<T> body
    ) {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(body);
        ForEach(items, options, (
            item,
            _
        ) => body(item));
    }

    /// <summary>
    /// Runs a bounded loop that supports early termination by the caller.
    /// </summary>
    /// <typeparam name="T">
    /// The item type.
    /// </typeparam>
    /// <param name="items">
    /// Independent inputs consumed by participating workers.
    /// </param>
    /// <param name="options">
    /// Parallelism ceiling and cancellation policy.
    /// </param>
    /// <param name="body">
    /// Item operation and access to the shared loop's stop state.
    /// </param>
    public void ForEach<T>(
        IEnumerable<T> items,
        ParallelOptions options,
        Action<T, ParallelLoopState> body
    ) {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(body);
        options.CancellationToken.ThrowIfCancellationRequested();

        // The foreground caller always participates, even when background work has saturated every helper.
        int limit = GetLimit(options);
        int helpers = 0;
        while (helpers + 1 < limit && m_compute.Wait(0))
        {
            helpers++;
        }
        try
        {
            var dispatch = new JobDispatch();
            using AsyncFlowControl flow = ExecutionContext.SuppressFlow();
            var limits = new ParallelOptions
            {
                MaxDegreeOfParallelism = helpers + 1,
                CancellationToken = options.CancellationToken,
                TaskScheduler = TaskScheduler.Default
            };
            Parallel.ForEach(items, limits, (
                item,
                state
            ) => dispatch.Run(() => body(item, state)));
        }
        finally
        {
            if (helpers > 0) m_compute.Release(helpers);
        }
    }

    /// <summary>
    /// Processes independent asynchronous items under the shared admission and compute limits.
    /// </summary>
    /// <typeparam name="T">
    /// The item type.
    /// </typeparam>
    /// <param name="items">
    /// The source sequence, consumed until completion or cancellation.
    /// </param>
    /// <param name="options">
    /// The caller's concurrency ceiling and cancellation policy.
    /// </param>
    /// <param name="body">
    /// The asynchronous item operation.
    /// </param>
    /// <returns>
    /// Completion after all admitted items retire, including failure or cancellation.
    /// </returns>
    public Task ForEachAsync<T>(
        IEnumerable<T> items,
        ParallelOptions options,
        Func<T, CancellationToken, ValueTask> body
    ) {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(body);

        var limits = new ParallelOptions
        {
            MaxDegreeOfParallelism = GetLimit(options),
            CancellationToken = options.CancellationToken
        };
        var dispatch = new JobDispatch();
        using AsyncFlowControl flow = ExecutionContext.SuppressFlow();
        return Parallel.ForEachAsync(items, limits, InvokeAsync);

        ValueTask InvokeAsync(
            T item,
            CancellationToken cancellationToken
        ) => new(RunIOAsync(() => dispatch.Invoke(() => body(item, cancellationToken).AsTask()), cancellationToken));
    }

    private int GetLimit(ParallelOptions options)
        => options.MaxDegreeOfParallelism < 0
           ? computeCapacity + 1
           : Math.Min(options.MaxDegreeOfParallelism, computeCapacity + 1);
}
