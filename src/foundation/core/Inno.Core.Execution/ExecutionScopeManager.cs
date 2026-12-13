using System;
using System.Collections.Immutable;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Execution;

/// <summary>
/// Owns the process lifetime execution slot map. Each asynchronous flow holds its own immutable view.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Execution.Tests.ExecutionSlotTests"/>
/// </remarks>
public sealed class ExecutionScopeManager
{
    private readonly AsyncLocal<ImmutableDictionary<object, IExecutionBinding>?> m_bindings = new();

    private ExecutionScopeManager()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(ExecutionScopeManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("Execution scopes must use the shared Core.Execution assembly.");
        }
    }

    /// <summary>
    /// Gets the process owner shared by all execution slots.
    /// </summary>
    public static ExecutionScopeManager instance { get; } = new();

    /// <summary>
    /// Captures the submitting flow's authorized slot bindings without copying services or unrelated ambient state.
    /// </summary>
    /// <returns>
    /// A reusable snapshot that observes subsequent revocation and enforces thread affinity on every access.
    /// </returns>
    public ExecutionScopeSnapshot Capture()
    {
        ImmutableDictionary<object, IExecutionBinding> authorized = bindings;
        foreach ((object slot, IExecutionBinding binding) in bindings)
        {
            if (!binding.isAccessible)
            {
                authorized = authorized.Remove(slot);
            }
        }
        return new ExecutionScopeSnapshot(authorized);
    }

    internal ImmutableDictionary<object, IExecutionBinding> bindings
    {
        get => m_bindings.Value ?? ImmutableDictionary<object, IExecutionBinding>.Empty;
        set => m_bindings.Value = value.IsEmpty ? null : value;
    }
}
