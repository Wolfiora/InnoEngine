using System;
using System.Collections.Generic;
using Inno.Core.Execution;

namespace Inno.Core.Jobs;

/// <summary>
/// Retains reusable slot storage while its domain owns a frame. Queue removal grants exclusive execution.
/// </summary>
internal sealed class JobRecord
{
    private readonly Action m_invoke;
    private Action<object?>? m_callback;
    private object? m_state;
    private ExecutionScopeSnapshot m_scope;

    internal JobRecord(JobDomain domain)
    {
        this.domain = domain;
        this.node = new LinkedListNode<JobRecord>(this);
        m_invoke = Invoke;
    }

    internal JobDomain domain { get; }
    internal LinkedListNode<JobRecord> node { get; }
    internal List<JobRecord> dependents { get; } = [];
    internal int remainingDependencies { get; set; }
    internal Exception? failure { get; set; }
    internal bool isCompleted { get; set; }

    internal void Prepare(
        Action<object?> callback,
        object? state,
        ExecutionScopeSnapshot scope
    ) {
        m_callback = callback;
        m_state = state;
        m_scope = scope;
        isCompleted = false;
    }

    internal void Execute()
    {
        Exception? fault = null;
        try
        {
            m_scope.Run(m_invoke);
        }
        catch (Exception exception)
        {
            fault = exception;
        }

        if (fault is null || new RetirementFailure(fault).FindPending() is null)
        {
            m_callback = null;
            m_state = null;
            m_scope = default;
        }
        domain.Finish(this, fault);
    }

    private void Invoke()
    {
        using IDisposable binding = FrameWorkerManager.instance.Enter(domain);
        m_callback!(m_state);
    }
}
