using System;
using System.Runtime.Loader;
using Inno.Core.Execution;
using Inno.Native.Bgfx;

namespace Inno.Adapter.Rendering.Bgfx;

/// <summary>
/// Owns admission to the native BGFX runtime and its device generation sequence for the process.
/// A failed initialization retains the generation until its API thread completes native shutdown.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Adapter.Rendering.Bgfx.Native.Tests.BgfxProcessLifetimeTests"/>
/// Only the default load context may expose an owner for the process-wide native runtime.
/// </remarks>
internal sealed class BgfxProcessDeviceManager
{
    private static readonly BgfxProcessDeviceManager OWNER = new();

    private readonly object m_sync = new();
    private uint m_lastGeneration;
    private uint m_activeGeneration;
    private int m_ownerThreadID;
    private bool m_singleThreadedRuntimeConsumed;
    private BgfxNativeModule? m_pendingModule;
    private bool m_shutdownPending;
    private bool m_retryInProgress;

    private BgfxProcessDeviceManager() {}

    internal static BgfxProcessDeviceManager instance
    {
        get
        {
            if (AssemblyLoadContext.GetLoadContext(typeof(BgfxProcessDeviceManager).Assembly) != AssemblyLoadContext.Default)
            {
                throw new InvalidOperationException("BGFX devices must use the shared rendering adapter in the default load context.");
            }
            return OWNER;
        }
    }

    /// <summary>
    /// Reserves a unique nonzero generation before the first native call.
    /// </summary>
    internal uint Acquire()
    {
        lock (m_sync)
        {
            if (m_pendingModule is null)
            {
                return ReserveGeneration();
            }
            if (Environment.CurrentManagedThreadId != m_ownerThreadID)
            {
                throw new RetirementPendingException("BGFX initialization cleanup must retry on its owning API thread.");
            }
            if (m_retryInProgress)
            {
                throw new RetirementPendingException("BGFX initialization cleanup is already being retried.");
            }
            m_retryInProgress = true;
        }

        try
        {
            if (m_shutdownPending)
            {
                m_pendingModule.context.shutdown();
                m_shutdownPending = false;
            }
            m_pendingModule.Dispose();
        }
        catch (Exception exception)
        {
            lock (m_sync)
            {
                m_retryInProgress = false;
            }
            throw new RetirementPendingException("BGFX failed-initialization cleanup is still pending.", exception);
        }

        lock (m_sync)
        {
            m_retryInProgress = false;
            m_pendingModule = null;
            m_activeGeneration = 0;
            return ReserveGeneration();
        }
    }

    internal void MarkSingleThreadedEntered(uint generation)
    {
        lock (m_sync)
        {
            EnsureOwner(generation);
            m_singleThreadedRuntimeConsumed = true;
        }
    }

    internal void RetainFailedInitialization(
        uint generation,
        BgfxNativeModule module,
        bool shutdownPending
    ) {
        lock (m_sync)
        {
            EnsureOwner(generation);
            m_pendingModule = module;
            m_shutdownPending = shutdownPending;
        }
    }

    internal void Release(uint generation)
    {
        lock (m_sync)
        {
            EnsureOwner(generation);
            m_activeGeneration = 0;
        }
    }

    private uint ReserveGeneration()
    {
        if (m_activeGeneration != 0)
        {
            throw new InvalidOperationException("Only one BGFX device may own the native process runtime.");
        }
        if (m_singleThreadedRuntimeConsumed)
        {
            throw new InvalidOperationException("BGFX cannot be initialized again after this process entered single-threaded mode.");
        }

        // Exhaustion must fail before native initialization, since reusing a generation would revive stale handles.
        m_activeGeneration = checked(++m_lastGeneration);
        m_ownerThreadID = Environment.CurrentManagedThreadId;
        return m_activeGeneration;
    }

    private void EnsureOwner(uint generation)
    {
        if (generation == 0 || generation != m_activeGeneration || m_pendingModule is not null
            || Environment.CurrentManagedThreadId != m_ownerThreadID
        ) {
            throw new InvalidOperationException("Only the active BGFX device may change process ownership on its API thread.");
        }
    }
}
