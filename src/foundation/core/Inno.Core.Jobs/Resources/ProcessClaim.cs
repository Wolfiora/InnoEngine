using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

/// <summary>
/// Reserves a grant before launch until failed start, independent application handoff or confirmed exit.
/// </summary>
internal sealed class ProcessClaim : IDisposable
{
    private readonly JobProcessBudget m_processes;
    private readonly CancellationTokenSource m_cancellation;
    private readonly object m_sync;
    private readonly Dictionary<object, int>? m_children;
    private readonly object m_identity = new();
    private CountdownEvent? m_entry;

    internal ProcessClaim(
        JobProcessBudget processes,
        object sync,
        (CancellationTokenSource stop, CountdownEvent outstanding, Dictionary<object, int> children)? entry,
        CancellationToken cancellationToken
    ) {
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
        m_processes.Release(m_identity);
        lock (m_sync)
        {
            m_children?.Remove(m_identity);
            m_entry?.Signal();
            m_entry = null;
        }
    }

    internal int quota { get; private set; }
    internal CancellationToken cancellationToken => m_cancellation.Token;

    internal void Attach(int processID)
    {
        m_processes.Attach(m_identity, processID);
        lock (m_sync)
        {
            m_children?.Add(m_identity, processID);
        }
    }

    internal async Task ReserveAsync(
        string executable,
        int minimum,
        int maximum,
        bool wait,
        object? group
    ) => quota = await m_processes.AcquireAsync(m_identity, executable, minimum, maximum, wait, group, cancellationToken)
        .ConfigureAwait(false);
}
