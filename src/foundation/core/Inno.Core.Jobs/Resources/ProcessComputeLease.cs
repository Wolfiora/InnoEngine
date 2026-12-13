using System;
using System.Threading;

namespace Inno.Core.Jobs;

/// <summary>
/// Retains compute for one active protocol exchange. The process lifetime is owned separately by Jobs.
/// </summary>
public sealed class ProcessComputeLease : IDisposable
{
    private readonly string m_role;
    private JobComputeBudget? m_owner;

    internal ProcessComputeLease(
        JobComputeBudget owner,
        string role,
        int quota
    ) {
        m_owner = owner;
        m_role = role;
        this.quota = quota;
    }

    /// <summary>
    /// Gets the number of compute units the child may use for this exchange.
    /// </summary>
    public int quota { get; }

    /// <summary>
    /// Returns the grant once after the reply or confirmed child exit.
    /// </summary>
    public void Dispose() => Interlocked.Exchange(ref m_owner, null)?.Release(m_role, quota);
}
