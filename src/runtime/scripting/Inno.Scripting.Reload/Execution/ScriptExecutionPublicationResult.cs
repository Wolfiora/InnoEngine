using System;
using System.Runtime.ExceptionServices;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Describes one owner-thread publication poll. Only a published identity may submit work.
/// </summary>
/// <param name="state">
/// Current publication state.
/// </param>
/// <param name="identity">
/// Exact candidate or active generation observed by this poll, when available.
/// </param>
/// <param name="reason">
/// Reason for a failed or displaced publication.
/// </param>
/// <param name="detail">
/// Diagnostic collected before the generation released its resources.
/// </param>
public readonly record struct ScriptExecutionPublicationResult(
    ScriptExecutionPublication state,
    ScriptExecutionIdentity? identity,
    ScriptExecutionFailure reason = ScriptExecutionFailure.None,
    string? detail = null
) {
    internal Exception? failure { get; init; }

    /// <summary>
    /// Gets whether preparation failed on a transient transport error.
    /// </summary>
    public bool canRetry => failure is System.IO.IOException;

    /// <summary>
    /// Checks publication for a caller that cannot continue after losing its generation.
    /// </summary>
    /// <returns>
    /// True on publication and false while preparation continues.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The requested world failed or was displaced.
    /// </exception>
    public bool IsPublished()
    {
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return state switch
        {
            ScriptExecutionPublication.Published => true,
            ScriptExecutionPublication.Preparing => false,
            _ => throw new InvalidOperationException($"{identity} {reason}: {detail}")
        };
    }
}
