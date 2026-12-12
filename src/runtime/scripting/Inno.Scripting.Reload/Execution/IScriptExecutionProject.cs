using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Scripting.Reload;

/// <summary>
/// Supplies the project root and immutable runtime content to an execution session.
/// </summary>
public interface IScriptExecutionProject
{
    /// <summary>
    /// Gets the opened project directory shared with the worker.
    /// </summary>
    string projectDirectory { get; }

    /// <summary>
    /// Captures the current asset generation on the calling thread and lends its pack until the consumer completes.
    /// </summary>
    /// <typeparam name="TResult">
    /// The result of the consuming operation.
    /// </typeparam>
    /// <param name="consume">
    /// The asynchronous operation that copies the immutable pack into its private generation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels export and preparation.
    /// </param>
    /// <returns>
    /// The consumer's result after releasing the pack.
    /// </returns>
    Task<TResult> UseRuntimeContentPackAsync<TResult>(
        Func<string, CancellationToken, Task<TResult>> consume,
        CancellationToken cancellationToken = default
    );
}
