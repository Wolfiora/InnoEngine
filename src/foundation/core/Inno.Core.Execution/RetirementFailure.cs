using System;
using System.Collections.Generic;

namespace Inno.Core.Execution;

/// <summary>
/// Classifies a retirement failure while preserving the original exception tree.
/// </summary>
public readonly struct RetirementFailure
{
    private readonly Exception m_exception;

    /// <summary>
    /// Retains the original exception for classification and collection.
    /// </summary>
    /// <param name="exception">
    /// The failure reported during retirement.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The failure is null.
    /// </exception>
    public RetirementFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        m_exception = exception;
    }

    /// <summary>
    /// Finds unfinished retirement in an exception tree without discarding its contextual or sibling failures.
    /// </summary>
    /// <returns>
    /// A nested timeout when present, otherwise the first pending signal, or null when retirement is not pending.
    /// Callers must propagate and retain the original exception rather than replacing it with this classification.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The value is uninitialized.
    /// </exception>
    public RetirementPendingException? FindPending()
    {
        Exception exception = m_exception ?? throw new InvalidOperationException("No retirement failure was supplied.");
        if (exception is RetirementPendingException pending)
        {
            return pending.InnerException is Exception detail
                   && new RetirementFailure(detail).FindPending() is RetirementTimeoutException terminal
                   ? terminal
                   : pending;
        }
        if (exception is not AggregateException aggregate)
        {
            return exception.InnerException is Exception cause ? new RetirementFailure(cause).FindPending() : null;
        }
        RetirementPendingException? result = null;
        foreach (Exception inner in aggregate.InnerExceptions)
        {
            RetirementPendingException? found = new RetirementFailure(inner).FindPending();
            if (found is RetirementTimeoutException)
            {
                return found;
            }
            result ??= found;
        }
        return result;
    }

    /// <summary>
    /// Retains ordinary failure branches across pending retries without recording transient pending signals as completed work.
    /// </summary>
    /// <param name="failures">
    /// The owner's failure collection; existing exception instances are not added twice.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The failure collection is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The value is uninitialized.
    /// </exception>
    public void CollectCompletedFailures(ICollection<Exception> failures)
    {
        Exception exception = m_exception ?? throw new InvalidOperationException("No retirement failure was supplied.");
        ArgumentNullException.ThrowIfNull(failures);
        if (exception is RetirementPendingException pending)
        {
            if (pending.InnerException is Exception detail)
            {
                new RetirementFailure(detail).CollectCompletedFailures(failures);
            }
            return;
        }
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                new RetirementFailure(inner).CollectCompletedFailures(failures);
            }
            return;
        }
        if (FindPending() is not null && exception.InnerException is Exception cause)
        {
            new RetirementFailure(cause).CollectCompletedFailures(failures);
            return;
        }
        foreach (Exception previous in failures)
        {
            if (ReferenceEquals(previous, exception))
            {
                return;
            }
        }
        failures.Add(exception);
    }
}
