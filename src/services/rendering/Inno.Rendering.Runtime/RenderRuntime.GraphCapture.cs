using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Rendering;
using Inno.Scripting.Api;

namespace Inno.Rendering.Runtime;

public sealed partial class RenderRuntime
{
    private TaskCompletionSource<RenderGraphSnapshot>? m_graphCapture;

    /// <summary>
    /// Requests an inspection snapshot of the next final graph after its frame has been submitted.
    /// </summary>
    /// <returns>
    /// The detached compilation snapshot, including a rejected compilation when it produces no graph.
    /// Requests made before the same compilation share one capture. Submission failure faults the task.
    /// The task is canceled if the runtime retires before capture.
    /// </returns>
    [ScriptingApiIgnore]
    public Task<RenderGraphSnapshot> RequestGraphCaptureAsync()
    {
        lock (m_requestLock)
        {
            EnsureActive();
            m_graphCapture ??= new TaskCompletionSource<RenderGraphSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            return m_graphCapture.Task;
        }
    }

    private TaskCompletionSource<RenderGraphSnapshot>? TakeGraphCapture()
        => Interlocked.Exchange(ref m_graphCapture, null);
}
