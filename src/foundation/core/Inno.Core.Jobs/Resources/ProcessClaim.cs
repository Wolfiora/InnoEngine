using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

/// <summary>
/// Reserves an entire grant before launch and retains it until failed start or confirmed exit.
/// </summary>
internal sealed class ProcessClaim : IDisposable
{
    private readonly SemaphoreSlim m_processes;
    private readonly CancellationTokenSource m_cancellation;
    private readonly object m_sync;
    private readonly Dictionary<object, int>? m_children;
    private readonly object m_identity = new();
    private CountdownEvent? m_entry;
    private int m_reserved;

    internal ProcessClaim(
        SemaphoreSlim processes,
        int quota,
        object sync,
        (CancellationTokenSource stop, CountdownEvent outstanding, Dictionary<object, int> children)? entry,
        CancellationToken cancellationToken
    ) {
        this.quota = quota;
        m_processes = processes;
        m_entry = entry?.outstanding;
        m_sync = sync;
        m_children = entry?.children;
        m_cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, entry?.stop.Token ?? default);
        m_entry?.AddCount();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_cancellation.Dispose();
        int permits = Interlocked.Exchange(ref m_reserved, 0);
        if (permits > 0) m_processes.Release(permits);
        LeaveEntry();
    }

    internal int quota { get; }
    internal CancellationToken cancellationToken => m_cancellation.Token;

    internal void Attach(int processID)
    {
        lock (m_sync)
        {
            m_children?.Add(m_identity, processID);
        }
    }

    internal void LeaveEntry()
    {
        lock (m_sync)
        {
            m_children?.Remove(m_identity);
            m_entry?.Signal();
            m_entry = null;
        }
    }

    internal async Task ReserveAsync(
        SemaphoreSlim launch,
        bool wait
    ) {
        // Only two partially admitted requests can deadlock. Single-unit roles reserve
        // atomically and need not fail while another child holds the multi-unit gate.
        int timeout = wait ? Timeout.Infinite : 0;
        if (quota > 1 && !await launch.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Another child is reserving process capacity.");
        }
        try
        {
            while (m_reserved < quota)
            {
                if (!await m_processes.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException($"No child process grant of {quota} is available.");
                }
                m_reserved++;
            }
        }
        finally
        {
            if (quota > 1) launch.Release();
        }
    }
}
