using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Inno.Core.Jobs;

/// <summary>
/// Holds one dedicated worker claim until the owner has stopped the loop and joined its thread.
/// </summary>
public sealed class DedicatedThreadLease : IDisposable
{
    private readonly Thread m_thread;
    private SemaphoreSlim? m_claim;
    private ExceptionDispatchInfo? m_failure;

    internal DedicatedThreadLease(
        string name,
        ThreadStart work,
        bool sta,
        SemaphoreSlim claim
    ) {
        m_claim = claim;
        m_thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception exception)
            {
                m_failure = ExceptionDispatchInfo.Capture(exception);
            }
        }) { IsBackground = true, Name = name };
        if (sta)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("STA workers require Windows.");
            }
            m_thread.SetApartmentState(ApartmentState.STA);
        }
        m_thread.Start();
    }

    /// <summary>
    /// Waits for termination and reports a worker failure to the joining owner.
    /// </summary>
    /// <param name="timeout">
    /// The maximum join interval.
    /// </param>
    /// <returns>
    /// True after exit, or false while the thread still owns its claim.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The worker attempted to join itself.
    /// </exception>
    public bool Join(TimeSpan timeout)
    {
        if (Thread.CurrentThread == m_thread)
        {
            throw new InvalidOperationException($"Worker '{m_thread.Name}' cannot join itself.");
        }
        if (!m_thread.Join(timeout)) return false;

        Interlocked.Exchange(ref m_claim, null)?.Release();
        m_failure?.Throw();
        return true;
    }

    /// <summary>
    /// Joins a stopped worker. A timeout preserves the claim so the owner can retry.
    /// </summary>
    /// <exception cref="TimeoutException">
    /// The worker did not exit within the shutdown interval.
    /// </exception>
    public void Dispose()
    {
        if (!Join(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException($"Worker '{m_thread.Name}' did not stop.");
        }
    }
}
