using System;
using System.Collections.Immutable;

namespace Inno.Core.Execution;

/// <summary>
/// Borrows the submitting flow's revocable execution slots for a callback.
/// </summary>
public readonly struct ExecutionScopeSnapshot
{
    private readonly ImmutableDictionary<object, IExecutionBinding>? m_bindings;

    internal ExecutionScopeSnapshot(ImmutableDictionary<object, IExecutionBinding> bindings)
    {
        m_bindings = bindings;
    }

    /// <summary>
    /// Installs the captured slots for one call and restores the caller's slots on every exit.
    /// A default snapshot masks all slots.
    /// </summary>
    /// <param name="job">
    /// The synchronous callback. Its exceptions propagate to the caller.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The callback is null.
    /// </exception>
    public void Run(Action job)
    {
        ArgumentNullException.ThrowIfNull(job);

        ExecutionScopeManager manager = ExecutionScopeManager.instance;
        ImmutableDictionary<object, IExecutionBinding> previous = manager.bindings;
        manager.bindings = m_bindings ?? ImmutableDictionary<object, IExecutionBinding>.Empty;
        try
        {
            job();
        }
        finally
        {
            manager.bindings = previous;
        }
    }
}
