using System;
using System.Collections.Generic;

namespace Inno.Core.Execution;

/// <summary>
/// Reports that cancellation has begun but the owner must retain its dependencies until work drains.
/// </summary>
/// <remarks>
/// More specific retirement failures derive from this class so that callers can catch every pending retirement with one handler.
/// </remarks>
public class RetirementPendingException : InvalidOperationException
{
    /// <summary>
    /// Creates a retryable retirement barrier for an owner with unfinished work.
    /// </summary>
    /// <param name="message">
    /// The owner and work preventing synchronous release.
    /// </param>
    /// <param name="innerException">
    /// The original retirement failure, including any contextual wrappers, or null when there is no cause.
    /// </param>
    public RetirementPendingException(
        string message,
        Exception? innerException = null
    ) : base(message, innerException) {}
}
