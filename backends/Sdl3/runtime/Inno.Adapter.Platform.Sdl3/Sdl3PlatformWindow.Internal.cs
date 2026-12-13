using System;
using Inno.Adapter.Platform;
using Inno.Native.Sdl3;
using Inno.Platform;

namespace Inno.Adapter.Platform.Sdl3;

/// <summary>
/// Represents a native platform window.
/// </summary>
public sealed unsafe partial class Sdl3PlatformWindow
{
    private readonly SDLContext m_api;
    private readonly Sdl3NativeText m_text;
    private readonly Action<Sdl3PlatformWindow> m_onDisposed;
    private readonly int m_ownerThreadID;
    private readonly uint m_windowID;
    private readonly string m_title;
    private readonly bool m_ownsNativeWindow;
    private readonly PlatformNativeHandles m_nativeHandles;
    private readonly nint m_sdlWindowHandle;
    private SDLWindow* m_window;
    private int m_width;
    private int m_height;
    private int m_pixelWidth;
    private int m_pixelHeight;
    private bool m_isClosed;
    private bool m_isFocused;
    private bool m_hidden;
    private bool m_minimized;
    private bool m_disposed;

    internal Sdl3PlatformWindow(
        SDLWindow* window,
        string title,
        bool ownsNativeWindow,
        Sdl3WindowOperations operations,
        ISdl3HostIntegration hostIntegration,
        Action<Sdl3PlatformWindow> onDisposed,
        int ownerThreadID
    ) {
        m_api = operations.api;
        m_text = operations.text;
        m_onDisposed = onDisposed;
        m_ownerThreadID = ownerThreadID;
        m_window = window;
        m_sdlWindowHandle = (nint)window;
        m_title = title;
        m_ownsNativeWindow = ownsNativeWindow;
        m_windowID = m_api.Raw.GetWindowId(m_window);

        int currentWidth = 0;
        int currentHeight = 0;
        if (m_api.Raw.GetWindowSize(m_window, &currentWidth, &currentHeight) == 0)
        {
            throw new InvalidOperationException(m_text.ReadError() ?? "SDL_GetWindowSize failed.");
        }
        m_width = currentWidth;
        m_height = currentHeight;
        RefreshPixelSize();
        SDLWindowFlags flags = (SDLWindowFlags)m_api.Raw.GetWindowFlags(m_window);
        m_isFocused = hostIntegration.GetInitialFocus(operations, m_sdlWindowHandle);
        m_hidden = (flags & SDLWindowFlags.Hidden) != 0;
        m_minimized = (flags & SDLWindowFlags.Minimized) != 0;
        m_nativeHandles = hostIntegration.ResolveNativeSurface(operations, m_sdlWindowHandle);
    }

    /// <summary>
    /// Queues a close request for processing at the next platform safety point.
    /// </summary>
    public partial void RequestClose() => m_isClosed = true;

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public partial void Dispose()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThreadID)
        {
            throw new InvalidOperationException("SDL window disposal must run on its owner thread.");
        }
        if (m_disposed)
        {
            return;
        }

        if (m_window is not null && m_ownsNativeWindow)
        {
            m_api.Raw.DestroyWindow(m_window);
        }

        m_window = null;
        m_isClosed = true;
        m_isFocused = false;
        m_disposed = true;
        m_onDisposed(this);
    }

    internal SDLWindow* sdlWindow => m_window;
    internal bool ownsNativeWindow => m_ownsNativeWindow;
    internal bool isVisible => !m_hidden && !m_minimized;

    internal void UpdateLogicalSize(
        int width,
        int height
    ) {
        m_width = width;
        m_height = height;
        RefreshPixelSize();
    }

    internal void UpdatePixelSize(
        int width,
        int height
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        m_pixelWidth = width;
        m_pixelHeight = height;
    }

    internal void MarkClosed() => m_isClosed = true;

    internal void UpdateFocus(bool isFocused) => m_isFocused = isFocused;

    internal void UpdateVisibility(SDLEventType eventType)
    {
        switch (eventType)
        {
            case SDLEventType.WindowHidden:
                m_hidden = true;
                break;
            case SDLEventType.WindowShown:
                m_hidden = false;
                break;
            case SDLEventType.WindowMinimized:
                m_minimized = true;
                break;
            case SDLEventType.WindowRestored:
                m_minimized = false;
                break;
        }
    }

    private void RefreshPixelSize()
    {
        int pixelWidth = 0;
        int pixelHeight = 0;
        if (m_api.Raw.GetWindowSizeInPixels(m_window, &pixelWidth, &pixelHeight) == 0)
        {
            throw new InvalidOperationException(m_text.ReadError() ?? "SDL_GetWindowSizeInPixels failed.");
        }
        UpdatePixelSize(pixelWidth, pixelHeight);
    }
}
