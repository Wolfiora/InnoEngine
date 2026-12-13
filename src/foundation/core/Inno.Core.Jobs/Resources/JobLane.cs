using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

/// <summary>
/// Bounds outstanding operations separately from compute so waits never occupy workers.
/// </summary>
internal sealed class JobLane
{
    private readonly SemaphoreSlim m_admission;
    private readonly SemaphoreSlim? m_shutdown;
    private readonly JobComputeBudget? m_compute;
    private readonly string m_role = string.Empty;

    internal JobLane(
        SemaphoreSlim admission,
        SemaphoreSlim shutdown
    ) {
        m_admission = admission;
        m_shutdown = shutdown;
    }

    internal JobLane(
        SemaphoreSlim admission,
        string role,
        JobComputeBudget compute
    ) {
        m_admission = admission;
        m_role = role;
        m_compute = compute;
    }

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
        if (!m_admission.Wait(0))
        {
            m_compute?.Reject(m_role, 1);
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
            if (m_shutdown is not null)
            {
                await m_shutdown.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await m_compute!.AcquireAsync(m_role, int.MaxValue, int.MaxValue, cancellationToken).ConfigureAwait(false);
            }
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
                m_shutdown?.Release();
                m_compute?.Release(m_role, 1);
            }
            return await pending.ConfigureAwait(false);
        }
        finally
        {
            m_admission.Release();
        }
    }
}
