using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Inno.Core.Execution;

/// <summary>
/// Executes independent operations with bounded assistance on the calling thread's behalf.
/// </summary>
public interface IParallelJobs
{
    /// <summary>
    /// Runs the loop on the caller and available workers and observes completion before returning.
    /// </summary>
    /// <typeparam name="T">
    /// The item type.
    /// </typeparam>
    /// <param name="items">
    /// The independent inputs.
    /// </param>
    /// <param name="options">
    /// The caller's concurrency ceiling and cancellation policy.
    /// </param>
    /// <param name="body">
    /// The operation for each input.
    /// </param>
    void ForEach<T>(
        IEnumerable<T> items,
        ParallelOptions options,
        Action<T> body
    );
}
