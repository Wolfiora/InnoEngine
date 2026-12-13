using System;

namespace Inno.Core.Execution;

/// <summary>
/// Retains a dedicated worker claim until the owning service confirms termination.
/// </summary>
public interface IDedicatedThreadLease : IDisposable
{
    /// <summary>
    /// Waits for the worker and propagates any failure from its callback.
    /// </summary>
    /// <param name="timeout">
    /// The join interval, including an infinite wait for mandatory drains.
    /// </param>
    /// <returns>
    /// True after termination or false if the claim is still held.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The worker attempted to join itself.
    /// </exception>
    bool Join(TimeSpan timeout);
}
