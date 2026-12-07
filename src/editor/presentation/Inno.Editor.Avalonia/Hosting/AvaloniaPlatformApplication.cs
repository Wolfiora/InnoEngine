using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using Inno.Adapter.Platform;
using Inno.Core.Events;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaPlatformApplication(
    Func<Window, (PlatformNativeHandles handles, IDisposable? owner)> createSurface,
    bool extendClientArea,
    bool useWindowIcon
) : IPlatformApplication
{
    private readonly Queue<Event> m_events = new();
    private AvaloniaPlatformWindow? m_window;
    private bool m_redrawPending;
    private bool m_disposed;

    /// <inheritdoc/>
    public event Action<uint>? redrawRequested;

    /// <inheritdoc/>
    public IPlatformWindow CreateWindow(PlatformWindowOptions options)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_window is not null)
        {
            throw new InvalidOperationException("The Avalonia desktop Editor owns one primary platform window.");
        }
        m_window = new AvaloniaPlatformWindow(options, createSurface, m_events.Enqueue, RequestRedraw, extendClientArea, useWindowIcon);
        return m_window;
    }

    /// <inheritdoc/>
    public bool PollEvent(out Event? evnt) => m_events.TryDequeue(out evnt);

    /// <inheritdoc/>
    public IReadOnlyList<IPlatformWindow> GetWindows() => m_window is null || m_window.isClosed ? [] : [m_window];

    /// <inheritdoc/>
    public void SetTextInput(PlatformTextInputRequest? request) => m_window?.SetTextInput(request);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_window?.Dispose();
        m_window = null;
        m_events.Clear();
    }

    private void RequestRedraw()
    {
        if (m_disposed || m_redrawPending)
        {
            return;
        }
        m_redrawPending = true;
        // Deliver resize redraws on the owner thread after Avalonia has arranged the viewport.
        Dispatcher.UIThread.Post(DispatchRedraw, DispatcherPriority.Loaded);
    }

    private void DispatchRedraw()
    {
        m_redrawPending = false;
        if (!m_disposed && m_window is { isClosed: false } window)
        {
            redrawRequested?.Invoke(window.windowID);
        }
    }
}
