using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Inno.Adapter.Platform;
using Inno.Core.Events;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaPlatformWindow : IPlatformWindow, INativeWindowSurface
{
    private const double EXTENDED_TITLE_BAR_HEIGHT = 42;
    private const double STARTUP_FRAME_INSET = 12;
    private readonly EditorBranding m_branding = new();

    private readonly Action<Event> m_enqueue;
    private readonly IDisposable? m_surfaceOwner;
    private readonly Action m_redraw;
    private readonly Dictionary<Window, uint> m_floatingWindows = [];
    private AvaloniaViewportTextInput? m_textInput;
    private uint m_nextWindowID = 1;
    private int m_normalWidth;
    private int m_normalHeight;
    private Size? m_savedNormalSize;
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
        m_enqueue = evnt =>
        {
            if (!m_disposed)
            {
                enqueue(evnt);
            }
        };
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
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowDecorations = WindowDecorations.BorderOnly,
            ExtendClientAreaToDecorationsHint = extendClientArea,
            ExtendClientAreaTitleBarHeightHint = EXTENDED_TITLE_BAR_HEIGHT,
            // The Editor captures layout and retires its floating hosts before disposing this window.
            ClosingBehavior = WindowClosingBehavior.OwnerWindowOnly
        };
        if (useWindowIcon)
        {
            window.Icon = m_branding.LoadIcon();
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
                if (args.Property == Window.WindowStateProperty || args.Property == Window.IsVisibleProperty)
                {
                    m_enqueue(new WindowVisibilityChangedEvent(windowID, IsPresentable(window)));
                }
                if (args.Property == Window.WindowStateProperty && window.WindowState != WindowState.Minimized)
                {
                    m_lastVisibleState = window.WindowState;
                    if (m_lastVisibleState == WindowState.Normal)
                    {
                        Dispatcher.UIThread.Post(() => FitNormalPlacement(), DispatcherPriority.Loaded);
                    }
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
            this.input = new AvaloniaWindowInput(window, windowID, m_enqueue);
            (this.nativeHandles, m_surfaceOwner) = createSurface(window);
            if (options.visible)
            {
                FitNormalPlacement(beforeShow: true);
                window.Show();
                FitNormalPlacement();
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
            m_floatingWindows.Clear();
            window.Close();
        }
        finally
        {
            m_surfaceOwner?.Dispose();
        }
    }

    internal Window window { get; }
    internal AvaloniaWindowInput input { get; }

    internal (int width, int height) normalSize => (m_normalWidth, m_normalHeight);

    internal WindowState lastVisibleState => m_lastVisibleState;

    internal void RestorePlacement(AvaloniaWorkbenchLayout layout)
    {
        m_normalWidth = Math.Max(layout.width, (int)window.MinWidth);
        m_normalHeight = Math.Max(layout.height, (int)window.MinHeight);
        m_savedNormalSize = new Size(m_normalWidth, m_normalHeight);
        if (window.WindowState == WindowState.Normal)
        {
            window.Width = m_normalWidth;
            window.Height = m_normalHeight;
            FitNormalPlacement();
            if (window.IsVisible && layout.windowState != WindowState.Normal)
            {
                // Let the platform record the fitted normal frame before maximizing the window.
                window.UpdateLayout();
                m_savedNormalSize = new Size(m_normalWidth, m_normalHeight);
            }
        }
        window.WindowState = layout.windowState;
    }

    internal bool TryGetWindowID(
        Window host,
        out uint id
    ) {
        if (m_disposed)
        {
            id = 0;
            return false;
        }
        if (ReferenceEquals(host, window))
        {
            id = windowID;
            return true;
        }
        return m_floatingWindows.TryGetValue(host, out id);
    }

    internal bool ContainsWindowID(uint id) => !m_disposed && (id == windowID || m_floatingWindows.ContainsValue(id));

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
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (ReferenceEquals(host, window) || m_floatingWindows.ContainsKey(host))
        {
            return;
        }
        uint id = checked(++m_nextWindowID);
        m_floatingWindows.Add(host, id);
        _ = new AvaloniaWindowInput(host, id, Enqueue);
        host.Activated += (
            _,
            _
        ) => Enqueue(new WindowFocusChangedEvent(id, true));
        host.Deactivated += (
            _,
            _
        ) => Enqueue(new WindowFocusChangedEvent(id, false));
        host.SizeChanged += (
            _,
            _
        ) => ReportSize();
        host.ScalingChanged += (
            _,
            _
        ) => ReportSize();
        host.PropertyChanged += (
            _,
            args
        ) =>
        {
            if (args.Property == Window.WindowStateProperty || args.Property == Window.IsVisibleProperty)
            {
                Enqueue(new WindowVisibilityChangedEvent(id, IsPresentable(host)));
            }
        };
        host.Closed += (
            _,
            _
        ) =>
        {
            if (!IsCurrent())
            {
                return;
            }
            if (m_textInput?.host == host)
            {
                SetTextInput(null);
            }
            m_floatingWindows.Remove(host);
            m_enqueue(new WindowCloseEvent(id));
        };
        if (host.IsActive)
        {
            Enqueue(new WindowFocusChangedEvent(id, true));
        }

        bool IsCurrent() => m_floatingWindows.TryGetValue(host, out uint current) && current == id;

        void Enqueue(Event evnt)
        {
            if (IsCurrent())
            {
                m_enqueue(evnt);
            }
        }

        void ReportSize()
        {
            if (IsCurrent())
            {
                m_enqueue(new WindowResizeEvent(id, (int)Math.Ceiling(host.ClientSize.Width), (int)Math.Ceiling(host.ClientSize.Height)));
                m_redraw();
            }
        }
    }

    private bool IsPresentable(Window host) => host.IsVisible && host.WindowState != WindowState.Minimized;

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

    private void FitNormalPlacement(bool beforeShow = false)
    {
        if (m_disposed || (!beforeShow && !window.IsVisible) || window.WindowState != WindowState.Normal)
        {
            return;
        }
        Size requestedSize = m_savedNormalSize ?? new Size(window.Width, window.Height);
        Screen? screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        PixelRect? workingArea = screen?.WorkingArea;
        double scale = beforeShow ? screen?.Scaling ?? window.DesktopScaling : window.DesktopScaling;
        Size clientSize = window.ClientSize;
        Size frameSize = window.FrameSize ?? clientSize;
        // Keep room for the frame while Avalonia is preparing the first native window.
        double minimumFrameAllowance = beforeShow ? 2 * STARTUP_FRAME_INSET : 0;
        double borderWidth = Math.Max(minimumFrameAllowance, frameSize.Width - clientSize.Width);
        double borderHeight = Math.Max(minimumFrameAllowance, frameSize.Height - clientSize.Height);
        double fittedWidth = requestedSize.Width;
        double fittedHeight = requestedSize.Height;
        if (workingArea is { Width: > 0, Height: > 0 } bounds)
        {
            fittedWidth = Math.Max(window.MinWidth, Math.Min(fittedWidth, Math.Floor(bounds.Width / scale - borderWidth)));
            fittedHeight = Math.Max(window.MinHeight, Math.Min(fittedHeight, Math.Floor(bounds.Height / scale - borderHeight)));
        }
        window.Width = fittedWidth;
        window.Height = fittedHeight;
        if (m_savedNormalSize is not null)
        {
            m_normalWidth = (int)fittedWidth;
            m_normalHeight = (int)fittedHeight;
            m_savedNormalSize = null;
            // A native restore can keep its zoomed frame even when Width and Height already match the saved size.
            if (clientSize != new Size(fittedWidth, fittedHeight))
            {
                window.InvalidateMeasure();
            }
        }

        if (beforeShow || workingArea is not { Width: > 0, Height: > 0 } area)
        {
            return;
        }
        PixelSize fittedFrame = PixelSize.FromSize(new Size(fittedWidth + borderWidth, fittedHeight + borderHeight), scale);
        PixelPoint position = window.Position;
        int x = Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - fittedFrame.Width));
        int y = Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - fittedFrame.Height));
        if (x != position.X || y != position.Y)
        {
            window.Position = new PixelPoint(x, y);
        }
    }

    private void ReportResize(Action redraw)
    {
        if (!m_disposed)
        {
            if (window.WindowState == WindowState.Normal && m_savedNormalSize is null)
            {
                m_normalWidth = width;
                m_normalHeight = height;
            }
            m_enqueue(new WindowResizeEvent(windowID, width, height));
            redraw();
        }
    }

    private int ToDimension(
        double current,
        double initial
    ) => checked((int)Math.Ceiling(current > 0 ? current : initial));
}
