using System;
using System.Threading;

namespace Inno.Core.Execution;

/// <summary>
/// Supplies bounded long-running threads to owners with an explicit stop protocol.
/// </summary>
public interface IDedicatedThreads
{
    /// <summary>
    /// Starts a named worker and returns its join lease.
    /// </summary>
    /// <param name="name">
    /// The diagnostic thread name.
    /// </param>
    /// <param name="work">
    /// The worker loop stopped by the owner before disposal.
    /// </param>
    /// <returns>
    /// A lease that joins the worker before returning capacity.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No dedicated thread is available.
    /// </exception>
    IDedicatedThreadLease StartThread(
        string name,
        ThreadStart work
    );
}
