using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

/// <summary>
/// Bounds outstanding operations separately from compute so waits never occupy workers.
/// </summary>
internal sealed class JobLane(
    SemaphoreSlim admission,
    SemaphoreSlim execution
) {
    internal Task<T> SubmitAsync<T>(
        Func<T> work,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(work);

        return SubmitWaitAsync(() => Task.FromResult(work()), cancellationToken);
    }

    internal Task SubmitWaitAsync(
        Func<Task> work,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(work);

        return SubmitWaitAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    internal Task<T> SubmitWaitAsync<T>(
        Func<Task<T>> work,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(work);
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<T>(cancellationToken);
        var dispatch = new JobDispatch();
        if (!admission.Wait(0))
        {
            throw new InvalidOperationException("The job admission queue is full.");
        }

        using (ExecutionContext.SuppressFlow())
        {
            return ExecuteAsync(() => dispatch.Invoke(work), cancellationToken);
        }
    }

    private async Task<T> ExecuteAsync<T>(
        Func<Task<T>> work,
        CancellationToken cancellationToken
    ) {
        try
        {
            await execution.WaitAsync(cancellationToken).ConfigureAwait(false);
            Task<T> pending;
            try
            {
                // Await only dispatch here. The callback hands back its pending IO before the second await.
                pending = await Task.Factory.StartNew(
                    work,
                    cancellationToken,
                    TaskCreationOptions.DenyChildAttach,
                    TaskScheduler.Default
                ).ConfigureAwait(false);
            }
            finally
            {
                execution.Release();
            }
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            admission.Release();
        }
    }
}
