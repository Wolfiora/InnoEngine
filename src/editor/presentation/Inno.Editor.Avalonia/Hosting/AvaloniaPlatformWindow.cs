using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Inno.Adapter.Platform;
using Inno.Core.Events;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaPlatformWindow : IPlatformWindow, INativeWindowSurface
{
    private const double C_EXTENDED_TITLE_BAR_HEIGHT = 42;

    private readonly Action<Event> m_enqueue;
    private readonly IDisposable? m_surfaceOwner;
    private readonly Action m_redraw;
    private readonly Dictionary<Window, uint> m_floatingWindows = [];
    private AvaloniaViewportTextInput? m_textInput;
    private uint m_nextWindowID = 1;
    private int m_normalWidth;
    private int m_normalHeight;
    private WindowState m_lastVisibleState;
    private bool m_closeRequested;
    private bool m_disposed;

    internal AvaloniaPlatformWindow(
        PlatformWindowOptions options,
        Func<Window, (PlatformNativeHandles handles, IDisposable? owner)> createSurface,
        Action<Event> enqueue,
        Action redraw,
        bool extendClientArea,
        bool useWindowIcon
    ) {
        m_enqueue = enqueue;
        m_redraw = redraw;
        m_normalWidth = options.width;
        m_normalHeight = options.height;
        this.window = new Window
        {
            Title = options.title,
            Width = options.width,
            Height = options.height,
            MinWidth = 640,
            MinHeight = 360,
            CanResize = options.resizable,
            ExtendClientAreaToDecorationsHint = extendClientArea,
            // The Editor captures layout and retires its floating hosts before disposing this window.
            ClosingBehavior = WindowClosingBehavior.OwnerWindowOnly
        };
        if (useWindowIcon)
        {
            window.Icon = EditorBranding.LoadIcon();
        }
        if (window.ExtendClientAreaToDecorationsHint)
        {
            window.ExtendClientAreaTitleBarHeightHint = C_EXTENDED_TITLE_BAR_HEIGHT;
        }
        try
        {
            window.Classes.Add("editor-workbench");
            window.Closing += OnClosing;
            window.PropertyChanged += (
                _,
                args
            ) =>
            {
                if (args.Property == Window.WindowStateProperty && window.WindowState != WindowState.Minimized)
                {
                    m_lastVisibleState = window.WindowState;
                }
            };
            window.Activated += (
                _,
                _
            ) => m_enqueue(new WindowFocusChangedEvent(windowID, true));
            window.Deactivated += (
                _,
                _
            ) => m_enqueue(new WindowFocusChangedEvent(windowID, false));
            window.SizeChanged += (
                _,
                _
            ) => ReportResize(redraw);
            window.ScalingChanged += (
                _,
                _
            ) => ReportResize(redraw);
            _ = new AvaloniaWindowInput(window, windowID, m_enqueue);
            (this.nativeHandles, m_surfaceOwner) = createSurface(window);
            if (options.visible)
            {
                window.Show();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public PlatformNativeHandles nativeHandles { get; }

    /// <inheritdoc/>
    public bool supportsTextInput => true;

    /// <inheritdoc/>
    public uint windowID => 1;

    /// <inheritdoc/>
    public string title => window.Title ?? string.Empty;

    /// <inheritdoc/>
    public int width => ToDimension(window.ClientSize.Width, window.Width);

    /// <inheritdoc/>
    public int height => ToDimension(window.ClientSize.Height, window.Height);

    /// <inheritdoc/>
    public int pixelWidth => ToDimension(width * window.RenderScaling, width);

    /// <inheritdoc/>
    public int pixelHeight => ToDimension(height * window.RenderScaling, height);

    /// <inheritdoc/>
    public bool isClosed => m_disposed;

    /// <inheritdoc/>
    public bool isFocused => window.IsActive;

    /// <inheritdoc/>
    public void RequestClose()
    {
        if (!m_closeRequested && !m_disposed)
        {
            m_closeRequested = true;
            m_enqueue(new WindowCloseEvent(windowID));
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        try
        {
            SetTextInput(null);
            window.Close();
        }
        finally
        {
            m_surfaceOwner?.Dispose();
        }
    }

    internal Window window { get; }

    internal (int width, int height) normalSize => (m_normalWidth, m_normalHeight);

    internal WindowState lastVisibleState => m_lastVisibleState;

    internal void RestorePlacement(AvaloniaWorkbenchLayout layout)
    {
        int width = Math.Max(layout.width, (int)window.MinWidth);
        int height = Math.Max(layout.height, (int)window.MinHeight);
        window.Width = width;
        window.Height = height;
        m_normalWidth = width;
        m_normalHeight = height;
        window.WindowState = layout.windowState;
    }

    internal bool TryGetWindowID(
        Window host,
        out uint id
    ) {
        if (ReferenceEquals(host, window))
        {
            id = windowID;
            return true;
        }
        return m_floatingWindows.TryGetValue(host, out id);
    }

    internal bool ContainsWindowID(uint id) => id == windowID || m_floatingWindows.ContainsValue(id);

    internal void SetTextInput(PlatformTextInputRequest? request)
    {
        Window? host = null;
        if (request is not null)
        {
            if (request.windowID == windowID)
            {
                host = window;
            }
            else
            {
                foreach ((Window candidate, uint id) in m_floatingWindows)
                {
                    if (id == request.windowID)
                    {
                        host = candidate;
                        break;
                    }
                }
            }
        }
        AvaloniaViewport? viewport = host is { IsActive: true } ? host.FocusManager?.GetFocusedElement() as AvaloniaViewport : null;
        if (m_textInput?.viewport != viewport || m_textInput?.host != host)
        {
            m_textInput?.Detach();
            m_textInput = viewport is not null && host is not null ? new AvaloniaViewportTextInput(viewport, host) : null;
        }
        m_textInput?.Update(request);
    }

    internal void TrackFloatingWindow(Window host)
    {
        if (ReferenceEquals(host, window) || m_floatingWindows.ContainsKey(host))
        {
            return;
        }
        uint id = checked(++m_nextWindowID);
        m_floatingWindows.Add(host, id);
        _ = new AvaloniaWindowInput(host, id, m_enqueue);
        host.Activated += (
            _,
            _
        ) => m_enqueue(new WindowFocusChangedEvent(id, true));
        host.Deactivated += (
            _,
            _
        ) => m_enqueue(new WindowFocusChangedEvent(id, false));
        host.SizeChanged += (
            _,
            _
        ) => m_redraw();
        host.ScalingChanged += (
            _,
            _
        ) => m_redraw();
        host.Closed += (
            _,
            _
        ) =>
        {
            if (m_textInput?.host == host)
            {
                SetTextInput(null);
            }
            m_floatingWindows.Remove(host);
            m_enqueue(new WindowCloseEvent(id));
        };
        if (host.IsActive)
        {
            m_enqueue(new WindowFocusChangedEvent(id, true));
        }
    }

    private void OnClosing(
        object? sender,
        WindowClosingEventArgs args
    ) {
        if (!m_disposed)
        {
            args.Cancel = true;
            RequestClose();
        }
    }

    private void ReportResize(Action redraw)
    {
        if (!m_disposed)
        {
            if (window.WindowState == WindowState.Normal)
            {
                m_normalWidth = width;
                m_normalHeight = height;
            }
            m_enqueue(new WindowResizeEvent(windowID, width, height));
            redraw();
        }
    }

    private static int ToDimension(
        double current,
        double initial
    ) => checked((int)Math.Ceiling(current > 0 ? current : initial));
}
