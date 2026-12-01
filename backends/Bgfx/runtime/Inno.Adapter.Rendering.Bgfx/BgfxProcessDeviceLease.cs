using System;
using Inno.Core.Execution;

namespace Inno.Adapter.Rendering.Bgfx;

/// <summary>
/// Serializes ownership of BGFX's process-global native runtime and retains failed initialization cleanup for retry.
/// </summary>
internal sealed class BgfxProcessDeviceLease : IDisposable
{
    private static readonly object SYNC = new();
    private static BgfxProcessDeviceLease? s_active;
    private static bool s_singleThreadedRuntimeConsumed;

    private readonly bool m_singleThreaded;
    private readonly int m_ownerThreadID;
    private Action? m_pendingShutdown;
    private IDisposable? m_pendingDependent;
    private bool m_pendingShutdownComplete;
    private bool m_retryInProgress;
    private bool m_disposed;

    private BgfxProcessDeviceLease(bool singleThreaded)
    {
        m_singleThreaded = singleThreaded;
        m_ownerThreadID = Environment.CurrentManagedThreadId;
    }

    /// <summary>
    /// Releases active ownership after native shutdown; a consumed inline runtime remains unavailable.
    /// </summary>
    public void Dispose()
    {
        bool retryPending;
        lock (SYNC)
        {
            if (m_disposed)
            {
                return;
            }
            if (!ReferenceEquals(s_active, this))
            {
                throw new InvalidOperationException("BGFX process leases must be released by their owner.");
            }
            retryPending = m_pendingShutdown is not null || m_pendingDependent is not null;
            if (!retryPending)
            {
                m_disposed = true;
                s_active = null;
            }
        }
        if (retryPending)
        {
            RetryFailedInitialization();
        }
    }

    internal void RetainFailedInitialization(
        Action? shutdown,
        bool shutdownComplete,
        IDisposable? dependent
    ) {
        lock (SYNC)
        {
            if (!ReferenceEquals(s_active, this) || m_disposed)
            {
                throw new InvalidOperationException("Only the active BGFX process lease can retain failed initialization.");
            }
            if (m_pendingShutdown is not null || m_pendingDependent is not null)
            {
                throw new InvalidOperationException("The BGFX process lease already retains failed initialization.");
            }
            if (!shutdownComplete && shutdown is null)
            {
                throw new ArgumentException("A pending BGFX shutdown requires a retry action.", nameof(shutdown));
            }
            if (shutdownComplete && dependent is null)
            {
                throw new ArgumentException(
                    "A completed BGFX shutdown requires a dependent resource to retain.",
                    nameof(dependent)
                );
            }
            m_pendingShutdown = shutdown;
            m_pendingShutdownComplete = shutdownComplete;
            m_pendingDependent = dependent;
        }
    }

    internal void RetryFailedInitialization()
    {
        Action? shutdown;
        IDisposable? dependent;
        lock (SYNC)
        {
            if (!ReferenceEquals(s_active, this) || m_disposed)
            {
                throw new InvalidOperationException("The BGFX process lease is not active.");
            }
            if (Environment.CurrentManagedThreadId != m_ownerThreadID)
            {
                throw new RetirementPendingException("BGFX initialization cleanup must retry on its owning API thread.");
            }
            if (m_retryInProgress)
            {
                throw new RetirementPendingException("BGFX initialization cleanup is already being retried.");
            }
            if (m_pendingShutdown is null && m_pendingDependent is null)
            {
                throw new InvalidOperationException("The BGFX process lease has no failed initialization to retry.");
            }
            m_retryInProgress = true;
            shutdown = m_pendingShutdownComplete ? null : m_pendingShutdown;
            dependent = m_pendingDependent;
        }

        try
        {
            shutdown?.Invoke();
            lock (SYNC)
            {
                if (shutdown is not null)
                {
                    m_pendingShutdown = null;
                    m_pendingShutdownComplete = true;
                }
            }
            dependent?.Dispose();
            lock (SYNC)
            {
                if (dependent is not null && ReferenceEquals(m_pendingDependent, dependent))
                {
                    m_pendingDependent = null;
                }
                m_retryInProgress = false;
                m_disposed = true;
                s_active = null;
            }
        }
        catch (Exception failure)
        {
            lock (SYNC)
            {
                m_retryInProgress = false;
            }
            throw new RetirementPendingException(
                "BGFX failed-initialization cleanup is still owned by its process lease.",
                failure
            );
        }
    }

    internal void MarkSingleThreadedEntered()
    {
        lock (SYNC)
        {
            if (!ReferenceEquals(s_active, this) || m_disposed)
            {
                throw new InvalidOperationException("The BGFX process lease is not active.");
            }
            if (m_singleThreaded)
            {
                s_singleThreadedRuntimeConsumed = true;
            }
        }
    }

    internal static BgfxProcessDeviceLease Acquire(bool singleThreaded)
    {
        BgfxProcessDeviceLease? pending;
        lock (SYNC)
        {
            pending = s_active;
            if (pending is not null
                && pending.m_pendingShutdown is null
                && pending.m_pendingDependent is null
            ) {
                throw new InvalidOperationException("Only one BGFX device may own the native process runtime.");
            }
            if (pending is null && s_singleThreadedRuntimeConsumed)
            {
                throw new InvalidOperationException(
                    "BGFX cannot be initialized again after this process entered single-threaded mode."
                );
            }

            if (pending is null)
            {
                var lease = new BgfxProcessDeviceLease(singleThreaded);
                s_active = lease;
                return lease;
            }
        }

        pending.RetryFailedInitialization();
        return Acquire(singleThreaded);
    }
}
