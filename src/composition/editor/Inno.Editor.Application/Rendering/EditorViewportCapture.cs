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

    private readonly object m_sync = new();
    private CancellationTokenRegistration m_cancellationRegistration;
    private Task<RenderTextureReadbackResult>? m_readback;
    private bool m_readbackStarting;
    private bool m_cancelRequested;
    private bool m_registrationInitialized;
    private bool m_registrationRetirementRequested;
    private bool m_registrationDisposed;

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

    internal bool hasReadback
    {
        get
        {
            lock (m_sync)
            {
                return m_readback is not null;
            }
        }
    }

    internal bool readbackPending
    {
        get
        {
            lock (m_sync)
            {
                return m_readbackStarting || m_readback is { IsCompleted: false };
            }
        }
    }

    internal void RegisterCancellation()
    {
        CancellationTokenRegistration registration = cancellationToken.Register(
            static value => ((EditorViewportCapture)value!).CancelFromToken(),
            this
        );
        bool retire;
        lock (m_sync)
        {
            m_cancellationRegistration = registration;
            m_registrationInitialized = true;
            retire = m_registrationRetirementRequested || completion.Task.IsCompleted;
            if (retire)
            {
                m_registrationDisposed = true;
            }
        }
        if (retire)
        {
            registration.Dispose();
        }
    }

    internal bool TrySetCanceled()
    {
        bool pending;
        lock (m_sync)
        {
            if (completion.Task.IsCompleted)
            {
                return false;
            }
            m_cancelRequested = true;
            pending = m_readbackStarting || m_readback is { IsCompleted: false };
        }
        if (pending)
        {
            return false;
        }
        bool completed = completion.TrySetCanceled();
        if (completed)
        {
            RetireCancellationRegistration();
        }
        return completed;
    }

    internal bool TrySetException(Exception failure)
    {
        bool completed = completion.TrySetException(failure);
        if (completed)
        {
            RetireCancellationRegistration();
        }
        return completed;
    }

    internal bool TrySetException(IEnumerable<Exception> failures)
    {
        bool completed = completion.TrySetException(failures);
        if (completed)
        {
            RetireCancellationRegistration();
        }
        return completed;
    }

    internal bool TrySetResult(EditorViewportReadback result)
    {
        bool canceled;
        lock (m_sync)
        {
            canceled = m_cancelRequested;
        }
        if (canceled || cancellationToken.IsCancellationRequested)
        {
            return TrySetCanceled();
        }
        bool completed = completion.TrySetResult(result);
        if (completed)
        {
            RetireCancellationRegistration();
        }
        return completed;
    }

    internal bool StartReadback(Func<CancellationToken, Task<RenderTextureReadbackResult>> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        bool canceled;
        lock (m_sync)
        {
            if (completion.Task.IsCompleted || m_readback is not null || m_readbackStarting)
            {
                return false;
            }
            canceled = m_cancelRequested || cancellationToken.IsCancellationRequested;
            if (!canceled)
            {
                m_readbackStarting = true;
            }
        }
        if (canceled)
        {
            TrySetCanceled();
            return false;
        }

        Task<RenderTextureReadbackResult> readback;
        try
        {
            readback = start(cancellationToken);
            ArgumentNullException.ThrowIfNull(readback);
        }
        catch
        {
            bool cancel;
            lock (m_sync)
            {
                m_readbackStarting = false;
                cancel = m_cancelRequested || cancellationToken.IsCancellationRequested;
            }
            if (cancel)
            {
                TrySetCanceled();
            }
            throw;
        }
        lock (m_sync)
        {
            m_readback = readback;
            m_readbackStarting = false;
        }
        _ = readback.ContinueWith(Complete, TaskContinuationOptions.ExecuteSynchronously);
        return true;
    }

    internal void CompleteReadbackIfReady()
    {
        Task<RenderTextureReadbackResult>? readback;
        lock (m_sync)
        {
            readback = m_readback;
        }
        if (readback is { IsCompleted: true })
        {
            Complete(readback);
        }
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

    private void CancelFromToken() => TrySetCanceled();

    private void RetireCancellationRegistration()
    {
        CancellationTokenRegistration registration;
        lock (m_sync)
        {
            if (!m_registrationInitialized)
            {
                m_registrationRetirementRequested = true;
                return;
            }
            if (m_registrationDisposed)
            {
                return;
            }
            m_registrationDisposed = true;
            registration = m_cancellationRegistration;
        }
        registration.Dispose();
    }
}
