using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Rendering;
using Inno.Rendering;

namespace Inno.Editor.Application;

/// <summary>
/// Carries one pending viewport capture from the host into its copy pipeline.
/// </summary>
internal sealed class EditorViewportCapture(
    EditorViewportOutput output,
    CancellationToken cancellationToken
) {
    internal const string C_RESOURCE_SUFFIX = "/capture";

    private CancellationTokenRegistration m_cancellationRegistration;

    internal EditorViewportOutput output { get; } = output;
    internal string viewportID => output.viewportID;
    internal CancellationToken cancellationToken { get; } = cancellationToken;
    internal ulong? copiedFrame { get; set; }
    internal int waitedFrames { get; set; }

    internal TaskCompletionSource<EditorViewportReadback> completion { get; } = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    internal PersistentTextureHandle texture { get; set; }
    internal RenderTextureDescriptor? descriptor { get; set; }

    internal void RegisterCancellation()
    {
        m_cancellationRegistration = cancellationToken.Register(
            static value => ((EditorViewportCapture)value!).CancelFromToken(),
            this
        );
        if (completion.Task.IsCompleted)
        {
            m_cancellationRegistration.Dispose();
        }
    }

    internal bool TrySetCanceled()
    {
        bool completed = completion.TrySetCanceled();
        m_cancellationRegistration.Dispose();
        return completed;
    }

    internal bool TrySetException(Exception failure)
    {
        bool completed = completion.TrySetException(failure);
        m_cancellationRegistration.Dispose();
        return completed;
    }

    internal bool TrySetException(IEnumerable<Exception> failures)
    {
        bool completed = completion.TrySetException(failures);
        m_cancellationRegistration.Dispose();
        return completed;
    }

    internal bool TrySetResult(EditorViewportReadback result)
    {
        bool completed = completion.TrySetResult(result);
        m_cancellationRegistration.Dispose();
        return completed;
    }

    internal void Complete(Task<RenderTextureReadbackResult> readback)
    {
        if (readback.IsCompletedSuccessfully)
        {
            TrySetResult(new EditorViewportReadback(output, copiedFrame!.Value, readback.Result));
        }
        else if (readback.IsCanceled)
        {
            TrySetCanceled();
        }
        else
        {
            TrySetException(readback.Exception!.InnerExceptions);
        }
    }

    private void CancelFromToken() => completion.TrySetCanceled();
}
