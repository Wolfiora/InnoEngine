using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Rendering;
using Inno.Scripting.Api;

namespace Inno.Rendering.Runtime;

public sealed partial class RenderHostModule
{
    private TaskCompletionSource<RenderGraphSnapshot>? m_graphCapture;

    /// <summary>
    /// Requests an inspection snapshot of the next final frame graph compilation.
    /// </summary>
    /// <returns>
    /// The detached compilation snapshot. Requests made before the same compilation share one capture.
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

    private RenderGraphCompileResult CompileFrameGraph(RenderGraphBuilder graph)
    {
        if (Volatile.Read(ref m_graphCapture) is null)
        {
            return graph.Compile();
        }

        TaskCompletionSource<RenderGraphSnapshot>? request = Interlocked.Exchange(ref m_graphCapture, null);
        if (request is null)
        {
            return graph.Compile();
        }
        try
        {
            RenderGraphCompileResult result = graph.CompileWithSnapshot(m_frameIndex, out RenderGraphSnapshot snapshot);
            request.SetResult(snapshot);
            return result;
        }
        catch (Exception exception)
        {
            request.SetException(exception);
            throw;
        }
    }
}
