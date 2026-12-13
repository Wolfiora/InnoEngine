using System;
using System.Runtime.Loader;
using System.Threading;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Carries only authorized execution bindings across a worker boundary.
/// </summary>
internal readonly struct JobDispatch
{
    private readonly ExecutionScopeSnapshot? m_snapshot;

    /// <summary>
    /// Captures the submitting owner's live slot bindings unless flow is suppressed.
    /// </summary>
    public JobDispatch()
    {
        // Private MSBuild task contexts own infrastructure only and cannot bind an application slot.
        if (AssemblyLoadContext.GetLoadContext(typeof(ExecutionScopeManager).Assembly) == AssemblyLoadContext.Default)
        {
            m_snapshot = ExecutionContext.IsFlowSuppressed() ? default(ExecutionScopeSnapshot) : ExecutionScopeManager.instance.Capture();
        }
    }

    internal void Run(Action work)
    {
        if (m_snapshot is ExecutionScopeSnapshot snapshot)
        {
            snapshot.Run(work);
        }
        else
        {
            work();
        }
    }

    internal T Invoke<T>(Func<T> work)
    {
        T result = default!;
        Run(() => result = work());
        return result;
    }
}
