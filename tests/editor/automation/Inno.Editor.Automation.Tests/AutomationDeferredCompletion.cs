using System;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationDeferredCompletion
{
    private TaskCompletionSource<EditorActionResult>? m_completion;

    internal Task<EditorActionResult> task
        => m_completion?.Task ?? throw new InvalidOperationException("The deferred completion was not started.");

    internal void Begin()
    {
        if (m_completion is { Task.IsCompleted: false })
        {
            throw new InvalidOperationException("A deferred completion is still pending.");
        }
        m_completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal void Complete(EditorActionResult result)
    {
        if (m_completion is null || !m_completion.TrySetResult(result))
        {
            throw new InvalidOperationException("The deferred completion was not pending.");
        }
    }

    internal void Fail(Exception failure)
    {
        if (m_completion is null || !m_completion.TrySetException(failure))
        {
            throw new InvalidOperationException("The deferred completion was not pending.");
        }
    }
}
