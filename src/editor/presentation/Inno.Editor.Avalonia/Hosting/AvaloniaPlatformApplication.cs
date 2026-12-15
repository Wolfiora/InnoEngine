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
    private readonly Inno.Core.Execution.CollectibleObservers<Action<uint>> m_redrawRequestedObservers = new();
    private AvaloniaPlatformWindow? m_window;
    private bool m_creating;
    private bool m_disposed;

    /// <inheritdoc/>
    public event Action<uint>? redrawRequested
    {
        add => m_redrawRequestedObservers.Add(value);
        remove => m_redrawRequestedObservers.Remove(value);
    }

    /// <inheritdoc/>
    public IPlatformWindow CreateWindow(PlatformWindowOptions options)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_creating || m_window is { isClosed: false })
        {
            throw new InvalidOperationException("The Avalonia desktop Editor owns one primary platform window.");
        }
        m_creating = true;
        try
        {
            var candidate = new AvaloniaPlatformWindow(options, createSurface, DispatchRedraw, extendClientArea, useWindowIcon);
            if (m_disposed)
            {
                candidate.Dispose();
                throw new ObjectDisposedException(nameof(AvaloniaPlatformApplication));
            }
            m_window = candidate;
            return candidate;
        }
        finally
        {
            m_creating = false;
        }
    }

    /// <inheritdoc/>
    public bool PollEvent(out Event? evnt)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        evnt = null;
        return m_window is { isClosed: false } window && window.PollEvent(out evnt);
    }

    /// <inheritdoc/>
    public IReadOnlyList<IPlatformWindow> GetWindows()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_window is { isClosed: false } window ? [window] : [];
    }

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
    }

    private void DispatchRedraw(uint id) => m_redrawRequestedObservers.snapshot?.Invoke(id);
}
