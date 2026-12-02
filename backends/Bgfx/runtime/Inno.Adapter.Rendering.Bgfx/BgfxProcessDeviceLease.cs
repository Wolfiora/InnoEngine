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
            retryPending = m_pendingShutdown is not null;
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

    internal void RetainFailedInitialization(Action shutdown)
    {
        ArgumentNullException.ThrowIfNull(shutdown);
        lock (SYNC)
        {
            if (!ReferenceEquals(s_active, this) || m_disposed)
            {
                throw new InvalidOperationException("Only the active BGFX process lease can retain failed initialization.");
            }
            if (m_pendingShutdown is not null)
            {
                throw new InvalidOperationException("The BGFX process lease already retains failed initialization.");
            }
            m_pendingShutdown = shutdown;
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
            if (pending is not null && pending.m_pendingShutdown is null)
            {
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

    private void RetryFailedInitialization()
    {
        Action shutdown;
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
            shutdown = m_pendingShutdown
                       ?? throw new InvalidOperationException("The BGFX process lease has no failed initialization to retry.");
            m_retryInProgress = true;
        }

        try
        {
            shutdown();
            lock (SYNC)
            {
                m_pendingShutdown = null;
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
}
