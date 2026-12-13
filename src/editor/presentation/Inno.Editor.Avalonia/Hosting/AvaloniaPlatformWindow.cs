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

    private readonly IDisposable? m_surfaceOwner;
    private readonly Action<uint> m_redraw;
    private readonly Queue<(uint viewportID, Event evnt)> m_events = new();
    private readonly HashSet<uint> m_redraws = [];
    private readonly Dictionary<Window, uint> m_viewports = [];
    private readonly Dictionary<uint, (Window host, uint windowID)> m_routes = [];
    private readonly Stack<uint> m_availableIDs = [];
    private AvaloniaViewportTextInput? m_textInput;
    private uint m_nextViewportID = 1;
    private uint m_retiringWindowID;
    private int m_normalWidth;
    private int m_normalHeight;
    private Size? m_savedNormalSize;
    private WindowState m_lastVisibleState;
    private bool m_closeRequested;
    private bool m_disposed;

    internal AvaloniaPlatformWindow(
        PlatformWindowOptions options,
        Func<Window, (PlatformNativeHandles handles, IDisposable? owner)> createSurface,
        Action<uint> redraw,
        bool extendClientArea,
        bool useWindowIcon
    ) {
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
            m_viewports.Add(window, windowID);
            m_routes.Add(windowID, (window, windowID));
            window.Classes.Add("editor-workbench");
            window.Closing += OnClosing;
            window.PropertyChanged += (
                _,
                args
            ) =>
            {
                if (args.Property == Window.WindowStateProperty || args.Property == Window.IsVisibleProperty)
                {
                    EnqueuePrimary(new WindowVisibilityChangedEvent(windowID, IsPresentable(window)));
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
            ) => EnqueuePrimary(new WindowFocusChangedEvent(windowID, true));
            window.Deactivated += (
                _,
                _
            ) => EnqueuePrimary(new WindowFocusChangedEvent(windowID, false));
            window.SizeChanged += (
                _,
                _
            ) => ReportResize();
            window.ScalingChanged += (
                _,
                _
            ) => ReportResize();
            this.input = new AvaloniaWindowInput(window, windowID, EnqueuePrimary);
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
            EnqueuePrimary(new WindowCloseEvent(windowID));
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
        m_events.Clear();
        m_redraws.Clear();
        m_viewports.Clear();
        m_routes.Clear();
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
    internal AvaloniaWindowInput input { get; }

    internal (int width, int height) normalSize => (m_normalWidth, m_normalHeight);

    internal WindowState lastVisibleState => m_lastVisibleState;

    internal bool PollEvent(out Event? evnt)
    {
        // The previous close has now returned to the consumer for focus and input retirement.
        if (m_retiringWindowID != 0)
        {
            m_availableIDs.Push(m_retiringWindowID);
            m_retiringWindowID = 0;
        }
        while (m_events.TryDequeue(out (uint viewportID, Event evnt) pending))
        {
            if (pending.evnt is WindowCloseEvent close && close.windowID != windowID)
            {
                m_retiringWindowID = close.windowID;
            }
            else if (!m_routes.TryGetValue(pending.viewportID, out var route)
                     || pending.evnt is not WindowEvent && !IsPresentable(route.host)
            ) {
                continue;
            }
            evnt = pending.evnt;
            return true;
        }
        evnt = null;
        return false;
    }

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

    internal bool TryGetViewportID(
        Window host,
        out uint id
    ) {
        id = 0;
        return IsPresentable(host) && m_viewports.TryGetValue(host, out id);
    }

    internal bool TryGetWindowID(
        uint viewportID,
        out uint id
    ) {
        if (m_routes.TryGetValue(viewportID, out (Window host, uint windowID) route) && IsPresentable(route.host))
        {
            id = route.windowID;
            return true;
        }
        id = 0;
        return false;
    }

    internal void SetTextInput(PlatformTextInputRequest? request)
    {
        Window? host = null;
        if (request is not null)
        {
            foreach ((Window candidate, uint id) in m_routes.Values)
            {
                if (id == request.windowID && IsPresentable(candidate))
                {
                    host = candidate;
                    break;
                }
            }
        }
        AvaloniaViewport? viewport = host is { IsActive: true } ? host.FocusManager?.GetFocusedElement() as AvaloniaViewport : null;
        if (m_textInput?.viewport != viewport || m_textInput?.host != host || m_textInput?.HasOwner(request) == false)
        {
            m_textInput?.Detach();
            m_textInput = null;
            if (viewport is not null && host is not null)
            {
                uint viewportID = m_viewports[host];
                m_textInput = new AvaloniaViewportTextInput(viewport, host, evnt => m_events.Enqueue((viewportID, evnt)));
            }
        }
        m_textInput?.Update(request);
    }

    internal void TrackFloatingWindow(Window host)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_viewports.ContainsKey(host))
        {
            return;
        }
        // Attachments retain a unique viewport identity even when the platform recycles a window ID.
        uint viewportID = checked(++m_nextViewportID);
        uint id = m_availableIDs.TryPop(out uint available) ? available : viewportID;
        m_viewports.Add(host, viewportID);
        m_routes.Add(viewportID, (host, id));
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
            m_viewports.Remove(host);
            m_routes.Remove(viewportID);
            m_events.Enqueue((viewportID, new WindowCloseEvent(id)));
        };
        if (host.IsActive)
        {
            Enqueue(new WindowFocusChangedEvent(id, true));
        }

        bool IsCurrent() => m_routes.ContainsKey(viewportID);

        void Enqueue(Event evnt)
        {
            if (IsCurrent() && (evnt is WindowEvent || IsPresentable(host)))
            {
                m_events.Enqueue((viewportID, evnt));
            }
        }

        void ReportSize()
        {
            if (IsCurrent())
            {
                int logicalWidth = (int)Math.Ceiling(host.ClientSize.Width);
                int logicalHeight = (int)Math.Ceiling(host.ClientSize.Height);
                Enqueue(new WindowResizeEvent(id, logicalWidth, logicalHeight));
                RequestRedraw(viewportID);
            }
        }
    }

    private bool IsPresentable(Window host) => host.IsVisible && host.WindowState != WindowState.Minimized;

    private void EnqueuePrimary(Event evnt)
    {
        if (!m_disposed && (evnt is WindowEvent || IsPresentable(window)))
        {
            m_events.Enqueue((windowID, evnt));
        }
    }

    private void RequestRedraw(uint viewportID)
    {
        if (m_redraws.Add(viewportID) && m_redraws.Count == 1)
        {
            Dispatcher.UIThread.Post(DispatchRedraw, DispatcherPriority.Loaded);
        }
    }

    private void DispatchRedraw()
    {
        // One device frame draws every host. Prefer the primary when its presentation size also changed.
        uint target = 0;
        foreach (uint viewportID in m_redraws)
        {
            if (TryGetWindowID(viewportID, out uint id))
            {
                target = id;
                if (target == windowID) break;
            }
        }
        m_redraws.Clear();
        if (target != 0) m_redraw(target);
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

    private void ReportResize()
    {
        if (!m_disposed)
        {
            if (window.WindowState == WindowState.Normal && m_savedNormalSize is null)
            {
                m_normalWidth = width;
                m_normalHeight = height;
            }
            EnqueuePrimary(new WindowResizeEvent(windowID, width, height));
            RequestRedraw(windowID);
        }
    }

    private int ToDimension(
        double current,
        double initial
    ) => checked((int)Math.Ceiling(current > 0 ? current : initial));
}
