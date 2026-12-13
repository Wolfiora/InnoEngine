using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

/// <summary>
/// Owns a child and its quota until confirmed exit or acknowledged independent application handoff.
/// </summary>
public sealed class OwnedProcess : IDisposable, IAsyncDisposable
{
    private readonly object m_sync = new();
    private readonly ProcessClaim m_claim;
    private readonly bool m_independent;
    private readonly CancellationTokenRegistration m_registration;
    private bool m_transferred;
    private bool m_stopping;
    private bool m_exited;
    private bool m_disposed;
    private Exception? m_stopFailure;

    internal OwnedProcess(
        Process process,
        ProcessClaim claim,
        bool independent
    ) {
        this.process = process;
        m_claim = claim;
        m_independent = independent;
        m_registration = claim.cancellationToken.UnsafeRegister(static state => ((OwnedProcess)state!).Stop(), this);
        this.exit = ObserveExitAsync();
    }

    /// <summary>
    /// Gets the borrowed child handle for protocol streams. Only this lease may dispose the handle.
    /// </summary>
    public Process process { get; }

    /// <summary>
    /// Gets the confirmed exit code, including for a transferred application.
    /// </summary>
    public Task<int> exit { get; }

    /// <summary>
    /// Gets the number of process capacity units reserved at launch.
    /// </summary>
    public int quota => m_claim.quota;

    /// <summary>
    /// Releases an acknowledged independent entry from parent shutdown and capacity accounting
    /// while retaining its exit observer.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The child is a worker, has exited or is already stopping.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation was requested before the handoff.
    /// </exception>
    public void TransferToIndependentEntry()
    {
        lock (m_sync)
        {
            if (!m_independent || m_exited || m_stopping || m_transferred || process.HasExited)
            {
                throw new InvalidOperationException("Only a live independent entry may be transferred.");
            }
            m_claim.cancellationToken.ThrowIfCancellationRequested();
            m_transferred = true;
        }
        m_registration.Dispose();
        m_claim.Dispose();
    }

    /// <summary>
    /// Stops an owned child and waits for exit at a synchronous lifetime boundary.
    /// </summary>
    /// <exception cref="TimeoutException">
    /// Exit was not confirmed. The claim remains held until exit.
    /// </exception>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Terminates an owned process tree and closes the handle after exit.
    /// </summary>
    /// <returns>
    /// Completion after shutdown, or immediately for a transferred entry.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// Exit was not confirmed. The claim remains held until exit.
    /// </exception>
    public async ValueTask DisposeAsync()
    {
        Stop();
        lock (m_sync)
        {
            if (m_transferred || m_disposed) return;
            if (m_stopFailure is not null && !m_exited)
            {
                throw new InvalidOperationException("Child termination failed.", m_stopFailure);
            }
        }
        await exit.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        lock (m_sync)
        {
            if (m_disposed) return;

            process.Dispose();
            m_disposed = true;
        }
    }

    /// <summary>
    /// Observes concurrent stream pumps, terminating the child if a pump fails.
    /// </summary>
    /// <param name="pumps">
    /// Input and output tasks started before waiting for exit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the wait and requests termination of the owned tree.
    /// </param>
    /// <returns>
    /// The exit code after all pumps have completed.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// A pipe remained open after exit or shutdown exceeded its deadline.
    /// </exception>
    public async Task<int> DrainAsync(
        Task[] pumps,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(pumps);

        Task drained = Task.WhenAll(pumps);
        try
        {
            List<Task> pending = [.. pumps, exit];
            while (!exit.IsCompleted)
            {
                Task completed = await Task.WhenAny(pending).WaitAsync(cancellationToken).ConfigureAwait(false);
                await completed.ConfigureAwait(false);
                pending.Remove(completed);
            }
            int code = await exit.ConfigureAwait(false);
            await drained.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return code;
        }
        catch
        {
            Stop();
            await exit.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            try
            {
                await drained.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception) when (drained.IsCompleted)
            {
                // The first failure or caller cancellation takes precedence over pipe closure.
            }
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private void Stop()
    {
        lock (m_sync)
        {
            if (m_transferred || m_exited || m_disposed) return;
            if (m_stopping && m_stopFailure is null) return;

            m_stopping = true;
            m_stopFailure = null;
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                                              or Win32Exception
                                              or AggregateException
                                              or NotSupportedException
            )
            {
                m_stopFailure = exception;
            }
        }
    }

    private async Task<int> ObserveExitAsync()
    {
        await process.WaitForExitAsync().ConfigureAwait(false);
        int code = process.ExitCode;
        lock (m_sync)
        {
            m_exited = true;
            if (m_transferred)
            {
                // Handoff owns the registration and claim. Only the process handle remains here.
                process.Dispose();
                return code;
            }
        }
        await m_registration.DisposeAsync().ConfigureAwait(false);
        m_claim.Dispose();
        return code;
    }
}
