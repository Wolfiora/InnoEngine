using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Native.Sdl3;
using Inno.Platform;

namespace Inno.Adapter.Platform.Sdl3;

/// <summary>
/// Platform runtime entry point responsible for window creation and platform event polling.
/// </summary>
public sealed unsafe partial class Sdl3PlatformApplication
{
    private readonly CollectibleObservers<Action<uint>> m_redrawRequested = new();
    private readonly Sdl3NativeModule m_module;
    private readonly SDLContext m_api;
    private readonly ISdl3HostIntegration m_hostIntegration;
    private readonly int m_ownerThreadID = Environment.CurrentManagedThreadId;
    private readonly List<Event> m_pendingEvents = [];
    private readonly Dictionary<uint, Sdl3PlatformWindow> m_windows = [];
    private readonly HashSet<uint> m_composingWindows = [];
    private readonly HashSet<uint> m_endedCompositions = [];
    private readonly HashSet<(uint window, KeyCode key)> m_textKeys = [];
    private ImmutableArray<ExtensionRegistration> m_extensions = [];
    private SDLEventFilter? m_liveResizeEventWatch;
    private SDLMainThreadCallback? m_liveResizeMainThreadCallback;
    private unsafe delegate* unmanaged[Cdecl]<void*, SDLEvent*, byte> m_liveResizeEventWatchPointer;
    private unsafe delegate* unmanaged[Cdecl]<void*, void> m_liveResizeMainThreadCallbackPointer;
    private GCHandle m_liveResizeEventWatchHandle;
    private int m_liveResizeRedrawQueued;
    private uint m_liveResizeWindowID;
    private ExceptionDispatchInfo? m_redrawFailure;
    private bool m_dispatchingRedraw;
    private int m_dispatchDepth;
    private int m_pendingEventReadIndex;
    private bool m_disposing;
    private bool m_disposed;

    /// <summary>
    /// Attempts to dequeue the next backend-neutral platform event.
    /// </summary>
    /// <param name="evnt">
    /// The evnt consumed by poll event; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public partial bool PollEvent(out Event? evnt)
    {
        ValidateOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_redrawFailure?.Throw();

        if (TryDequeuePendingEvent(out evnt))
        {
            return true;
        }

        PollAndCoalescePendingEvents();
        if (TryDequeuePendingEvent(out evnt))
        {
            return true;
        }

        evnt = null;
        return false;
    }

    /// <summary>
    /// Retrieves the requested windows value from current authoritative state.
    /// </summary>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public partial IReadOnlyList<Sdl3PlatformWindow> GetWindows()
    {
        ValidateOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);

        return GetWindowsCore();
    }

    /// <summary>
    /// Registers a platform extension for the application lifetime.
    /// </summary>
    /// <param name="extension">
    /// The extension consumed by register extension; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated idisposable that represents the completed operation.
    /// </returns>
    public partial IDisposable RegisterExtension(ISdl3ApplicationExtension extension)
    {
        ValidateOwnerThread();
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(extension);
        if (m_disposing)
        {
            throw new InvalidOperationException("Cannot register an extension during application disposal.");
        }
        foreach (ExtensionRegistration current in m_extensions)
        {
            if (ReferenceEquals(extension, current.extension))
            {
                throw new InvalidOperationException("The platform extension is already registered.");
            }
        }
        var registration = new ExtensionRegistration(this, extension);
        m_extensions = m_extensions.Add(registration);
        return registration;
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public partial void Dispose()
    {
        ValidateOwnerThread();
        if (m_disposed)
        {
            return;
        }

        if (m_disposing || m_dispatchingRedraw || m_dispatchDepth != 0 || m_selectingFolder)
        {
            throw new InvalidOperationException("Cannot dispose the application inside a native callback or modal dialog.");
        }

        m_disposing = true;
        try
        {
            ReleaseApplication();
        }
        finally
        {
            m_disposing = false;
        }
    }

    private void ReleaseApplication()
    {
        if (m_liveResizeEventWatch is not null && m_liveResizeEventWatchHandle.IsAllocated)
        {
            nint userData = (nint)GCHandle.ToIntPtr(m_liveResizeEventWatchHandle);
            unsafe
            {
                m_api.Raw.RemoveEventWatch(m_liveResizeEventWatchPointer, (void*)userData);
            }
            // SDL may already have queued a redraw on another thread before watch removal.
            // Drain that callback on the owner thread while both delegates remain rooted.
            if (Volatile.Read(ref m_liveResizeRedrawQueued) != 0)
            {
                Volatile.Write(ref m_liveResizeWindowID, 0);
                m_api.Raw.PumpEvents();
                if (Volatile.Read(ref m_liveResizeRedrawQueued) != 0)
                {
                    throw new InvalidOperationException("The native redraw callback is still pending on the main thread.");
                }
            }
            m_liveResizeEventWatchHandle.Free();
            m_liveResizeEventWatch = null;
            m_liveResizeMainThreadCallback = null;
            unsafe
            {
                m_liveResizeEventWatchPointer = null;
                m_liveResizeMainThreadCallbackPointer = null;
            }
        }

        StopTextInput();
        ExceptionDispatchInfo? extensionFailure = null;
        foreach (ExtensionRegistration registration in m_extensions)
        {
            try
            {
                registration.extension?.OnApplicationDisposing(this);
            }
            catch (Exception failure)
            {
                extensionFailure ??= ExceptionDispatchInfo.Capture(failure);
            }
            registration.Dispose();
        }

        foreach (Sdl3PlatformWindow window in new List<Sdl3PlatformWindow>(m_windows.Values))
        {
            window.Dispose();
        }

        m_windows.Clear();
        RetireGamepads();
        m_api.QuitSubSystem(SDLInitFlags.Video | SDLInitFlags.Events | SDLInitFlags.Gamepad);
        m_redrawRequested.Clear();
        m_disposed = true;
        m_module.Dispose();
        extensionFailure?.Throw();
    }

    private unsafe void Initialize()
    {
        // Deliver the activating mouse press to the application as well as focusing the window.
        // This is required for first-click widgets, double-clicks, and drags across editor viewports.
        _ = m_api.SetHint(SDL.Constants.SDL_HINT_MOUSE_FOCUS_CLICKTHROUGH, "1");
        _ = m_api.SetHint(SDL.Constants.SDL_HINT_MOUSE_AUTO_CAPTURE, "0");

        m_hostIntegration.ConfigureInitialization(windowOperations);

        if (!m_api.Init(SDLInitFlags.Video | SDLInitFlags.Events | SDLInitFlags.Gamepad))
        {
            throw new InvalidOperationException(windowOperations.text.ReadError() ?? "SDL_Init failed.");
        }

        try
        {
            RegisterLiveResizeWatch();
        }
        catch
        {
            if (m_liveResizeEventWatchHandle.IsAllocated)
            {
                m_liveResizeEventWatchHandle.Free();
            }
            m_api.QuitSubSystem(SDLInitFlags.Video | SDLInitFlags.Events | SDLInitFlags.Gamepad);
            throw;
        }
    }

    private void RegisterLiveResizeWatch()
    {
        // Browser frames are already driven by requestAnimationFrame; SDL's native
        // resize callback is only needed by desktop window move/resize loops.
        if (!m_hostIntegration.capabilities.liveResize)
        {
            return;
        }

        m_liveResizeEventWatch = LiveResizeEventWatch;
        m_liveResizeMainThreadCallback = LiveResizeMainThreadCallback;
        m_liveResizeEventWatchPointer = (delegate* unmanaged[Cdecl]<void*, SDLEvent*, byte>)
            Marshal.GetFunctionPointerForDelegate(m_liveResizeEventWatch);
        m_liveResizeMainThreadCallbackPointer = (delegate* unmanaged[Cdecl]<void*, void>)
            Marshal.GetFunctionPointerForDelegate(m_liveResizeMainThreadCallback);
        m_liveResizeEventWatchHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        nint userData = (nint)GCHandle.ToIntPtr(m_liveResizeEventWatchHandle);
        if (m_api.Raw.AddEventWatch(m_liveResizeEventWatchPointer, (void*)userData) == 0)
        {
            throw new InvalidOperationException(windowOperations.text.ReadError() ?? "SDL_AddEventWatch failed.");
        }
    }

    private IReadOnlyList<Sdl3PlatformWindow> GetWindowsCore()
        => new List<Sdl3PlatformWindow>(m_windows.Values).AsReadOnly();

    private bool TryDequeuePendingEvent(out Event? evnt)
    {
        if (m_pendingEventReadIndex >= m_pendingEvents.Count)
        {
            evnt = null;
            return false;
        }

        evnt = m_pendingEvents[m_pendingEventReadIndex++];
        if (m_pendingEventReadIndex >= m_pendingEvents.Count)
        {
            m_pendingEvents.Clear();
            m_pendingEventReadIndex = 0;
        }

        return true;
    }

    private void PollAndCoalescePendingEvents()
    {
        m_pendingEvents.Clear();
        m_pendingEventReadIndex = 0;
        m_endedCompositions.Clear();

        Dictionary<PendingEventCoalesceKey, int> latestEventIndicesByKey = [];
        SDLEvent sdlEvent = default;
        while (m_api.Raw.PollEvent(&sdlEvent) != 0)
        {
            m_redrawFailure?.Throw();
            DispatchNativeEvent(ref sdlEvent);

            if (!TryTranslateEvent(ref sdlEvent, out Event? translatedEvent) || translatedEvent is null)
            {
                continue;
            }

            if (TryCreatePendingEventCoalesceKey(translatedEvent, out PendingEventCoalesceKey key)
                && latestEventIndicesByKey.TryGetValue(key, out int index)
            ) {
                m_pendingEvents[index] = translatedEvent;
                continue;
            }

            int nextIndex = m_pendingEvents.Count;
            m_pendingEvents.Add(translatedEvent);
            if (TryCreatePendingEventCoalesceKey(translatedEvent, out key))
            {
                latestEventIndicesByKey[key] = nextIndex;
            }
        }
    }

    private unsafe void DispatchNativeEvent(ref SDLEvent sdlEvent)
    {
        if (m_extensions.IsEmpty) return;
        var nativeEventData = new ReadOnlySpan<byte>(Unsafe.AsPointer(ref sdlEvent), sizeof(SDLEvent));
        m_dispatchDepth++;
        try
        {
            foreach (ExtensionRegistration registration in m_extensions)
            {
                registration.extension?.ProcessNativeEvent(this, nativeEventData);
            }
        }
        finally
        {
            m_dispatchDepth--;
        }
    }

    private void DispatchLiveResizeRedraw(uint windowID)
    {
        if (m_dispatchingRedraw || m_redrawFailure is not null)
        {
            return;
        }
        m_dispatchingRedraw = true;
        try
        {
            if (m_windows.TryGetValue(windowID, out Sdl3PlatformWindow? window))
            {
                int width = 0;
                int height = 0;
                if (m_api.Raw.GetWindowSize(window.sdlWindow, &width, &height) == 0)
                {
                    throw new InvalidOperationException(
                        windowOperations.text.ReadError() ?? "SDL_GetWindowSize failed during live resize."
                    );
                }
                window.UpdateLogicalSize(width, height);
            }
            foreach (ExtensionRegistration registration in m_extensions)
            {
                registration.extension?.PrepareLiveResizeWindow(this, windowID);
            }
            m_redrawRequested.snapshot?.Invoke(windowID);
        }
        finally
        {
            m_dispatchingRedraw = false;
        }
    }

    private unsafe bool TryTranslateEvent(
        ref SDLEvent sdlEvent,
        out Event? evnt
    ) {
        SDLEventType eventType = (SDLEventType)sdlEvent.Type;
        if (TryTranslateGamepad(ref sdlEvent, out evnt)) return true;
        if (eventType is SDLEventType.WindowFocusLost or SDLEventType.WindowHidden or SDLEventType.WindowCloseRequested)
        {
            if (sdlEvent.Window.WindowID == m_textInputWindowID) StopTextInput();
            uint window = sdlEvent.Window.WindowID;
            m_composingWindows.Remove(window);
            m_endedCompositions.Remove(window);
            m_textKeys.RemoveWhere(value => value.window == window);
        }
        switch (eventType)
        {
            case SDLEventType.Quit:
                evnt = new ApplicationQuitEvent();
                return true;

            case SDLEventType.WillEnterBackground:
                evnt = new ApplicationSuspensionChangedEvent(isSuspended: true);
                return true;

            case SDLEventType.DidEnterForeground:
                evnt = new ApplicationSuspensionChangedEvent(isSuspended: false);
                return true;

            case SDLEventType.WindowHidden:
            case SDLEventType.WindowMinimized:
            case SDLEventType.WindowShown:
            case SDLEventType.WindowRestored:
                if (m_windows.TryGetValue(sdlEvent.Window.WindowID, out Sdl3PlatformWindow? visibleWindow))
                {
                    visibleWindow.UpdateVisibility(eventType);
                    evnt = new WindowVisibilityChangedEvent(visibleWindow.windowID, visibleWindow.isVisible);
                    return true;
                }
                evnt = null;
                return false;

            case SDLEventType.WindowResized:
                if (m_windows.TryGetValue(sdlEvent.Window.WindowID, out Sdl3PlatformWindow? resizedWindow))
                {
                    resizedWindow.UpdateLogicalSize(sdlEvent.Window.Data1, sdlEvent.Window.Data2);
                }

                evnt = new WindowResizeEvent(sdlEvent.Window.WindowID, sdlEvent.Window.Data1, sdlEvent.Window.Data2);
                return true;

            case SDLEventType.WindowPixelSizeChanged:
                if (m_windows.TryGetValue(sdlEvent.Window.WindowID, out Sdl3PlatformWindow? pixelResizedWindow))
                {
                    pixelResizedWindow.UpdatePixelSize(sdlEvent.Window.Data1, sdlEvent.Window.Data2);
                    evnt = new WindowResizeEvent(
                        sdlEvent.Window.WindowID,
                        pixelResizedWindow.width,
                        pixelResizedWindow.height
                    );
                    return true;
                }

                evnt = null;
                return false;

            case SDLEventType.WindowCloseRequested:
                if (m_windows.TryGetValue(sdlEvent.Window.WindowID, out Sdl3PlatformWindow? closingWindow))
                {
                    closingWindow.MarkClosed();
                }

                evnt = new WindowCloseEvent(sdlEvent.Window.WindowID);
                return true;

            case SDLEventType.WindowFocusGained:
            case SDLEventType.WindowFocusLost:
            {
                bool isFocused = eventType == SDLEventType.WindowFocusGained;
                if (m_windows.TryGetValue(sdlEvent.Window.WindowID, out Sdl3PlatformWindow? focusedWindow))
                {
                    focusedWindow.UpdateFocus(isFocused);
                }
                evnt = new WindowFocusChangedEvent(sdlEvent.Window.WindowID, isFocused);
                return true;
            }

            case SDLEventType.KeyDown:
            {
                KeyCode key = TranslateKey(sdlEvent.Key.Key);
                KeyModifier modifiers = TranslateModifiers((SDLKeymod)sdlEvent.Key.Mod);
                bool textOwned = m_composingWindows.Contains(sdlEvent.Key.WindowID)
                                 || m_endedCompositions.Contains(sdlEvent.Key.WindowID)
                                 || m_textKeys.Contains((sdlEvent.Key.WindowID, key));
                if (textOwned) m_textKeys.Add((sdlEvent.Key.WindowID, key));
                evnt = new KeyPressedEvent(sdlEvent.Key.WindowID, key, modifiers, sdlEvent.Key.Repeat != 0, textOwned);
                return true;
            }

            case SDLEventType.KeyUp:
            {
                KeyCode key = TranslateKey(sdlEvent.Key.Key);
                KeyModifier modifiers = TranslateModifiers((SDLKeymod)sdlEvent.Key.Mod);
                evnt = new KeyReleasedEvent(sdlEvent.Key.WindowID, key, modifiers, m_textKeys.Remove((sdlEvent.Key.WindowID, key)));
                return true;
            }

            case SDLEventType.TextEditing:
            {
                string text = sdlEvent.Edit.Text is null ? string.Empty : Marshal.PtrToStringUTF8((nint)sdlEvent.Edit.Text) ?? string.Empty;
                uint window = sdlEvent.Edit.WindowId;
                TextComposition? composition = null;
                if (text.Length == 0)
                {
                    if (m_composingWindows.Remove(window)) m_endedCompositions.Add(window);
                }
                else
                {
                    m_composingWindows.Add(window);
                    int start = ToUtf16Offset(text, sdlEvent.Edit.Start);
                    int end = start < 0 ? -1 : ToUtf16Offset(text, sdlEvent.Edit.Start + Math.Max(sdlEvent.Edit.Length, 0));
                    composition = new TextComposition(text, start, end < 0 ? 0 : end - start);
                }
                evnt = new TextCompositionEvent(window, composition);
                return true;
            }

            case SDLEventType.TextInput:
            {
                string? text = sdlEvent.Text.Text is null
                               ? null
                               : Marshal.PtrToStringUTF8((nint)sdlEvent.Text.Text);
                if (!string.IsNullOrEmpty(text))
                {
                    if (m_composingWindows.Remove(sdlEvent.Text.WindowID))
                    {
                        m_endedCompositions.Add(sdlEvent.Text.WindowID);
                    }
                    evnt = new TextInputEvent(sdlEvent.Text.WindowID, text);
                    return true;
                }
                break;
            }

            case SDLEventType.MouseMotion:
                evnt = new MouseMovedEvent(sdlEvent.Motion.WindowID, sdlEvent.Motion.X, sdlEvent.Motion.Y);
                return true;

            case SDLEventType.MouseWheel:
            {
                float wheelX = sdlEvent.Wheel.X;
                float wheelY = sdlEvent.Wheel.Y;
                if (sdlEvent.Wheel.Direction == SDLMouseWheelDirection.MousewheelFlipped)
                {
                    wheelX = -wheelX;
                    wheelY = -wheelY;
                }

                evnt = new MouseScrolledEvent(sdlEvent.Wheel.WindowID, wheelX, wheelY);
                return true;
            }

            case SDLEventType.MouseButtonDown:
                if (TryTranslateMouseButton(sdlEvent.Button.Button, out MouseButton pressedButton))
                {
                    evnt = new MouseButtonPressedEvent(sdlEvent.Button.WindowID, pressedButton);
                    return true;
                }

                break;

            case SDLEventType.MouseButtonUp:
                if (TryTranslateMouseButton(sdlEvent.Button.Button, out MouseButton releasedButton))
                {
                    evnt = new MouseButtonReleasedEvent(sdlEvent.Button.WindowID, releasedButton);
                    return true;
                }

                break;
        }

        evnt = null;
        return false;
    }

    private unsafe byte LiveResizeEventWatch(
        void* userData,
        SDLEvent* evnt
    ) {
        if (userData is null || evnt is null)
        {
            return 1;
        }

        SDLEventType eventType = (SDLEventType)evnt->Type;
        if (eventType != SDLEventType.WindowExposed || evnt->Window.Data1 == 0)
        {
            return 1;
        }

        Volatile.Write(ref m_liveResizeWindowID, evnt->Window.WindowID);
        if (Interlocked.Exchange(ref m_liveResizeRedrawQueued, 1) == 0)
        {
            try
            {
                if (m_api.Raw.RunOnMainThread(m_liveResizeMainThreadCallbackPointer, userData, 0) == 0)
                {
                    Interlocked.Exchange(ref m_liveResizeRedrawQueued, 0);
                }
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref m_liveResizeRedrawQueued, 0);
                Interlocked.CompareExchange(ref m_redrawFailure, ExceptionDispatchInfo.Capture(exception), null);
            }
        }

        return 1;
    }

    private unsafe void LiveResizeMainThreadCallback(void* userData)
    {
        if (userData is null)
        {
            return;
        }

        uint windowID = Volatile.Read(ref m_liveResizeWindowID);
        Interlocked.Exchange(ref m_liveResizeRedrawQueued, 0);
        if (windowID != 0)
        {
            try
            {
                DispatchLiveResizeRedraw(windowID);
            }
            catch (Exception exception)
            {
                // Never unwind managed exceptions through SDL's native event callback.
                m_redrawFailure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }
    }

    private static int ToUtf16Offset(
        string text,
        int characters
    ) {
        if (characters < 0) return -1;
        int offset = 0;
        while (characters-- > 0 && offset < text.Length)
        {
            offset += char.IsSurrogatePair(text, offset) ? 2 : 1;
        }
        return offset;
    }

    private static KeyModifier TranslateModifiers(SDLKeymod modifiers)
    {
        uint sdlModifiers = (uint)modifiers;
        KeyModifier result = KeyModifier.None;

        if ((sdlModifiers & (SDL.Constants.SDL_KMOD_LSHIFT | SDL.Constants.SDL_KMOD_RSHIFT)) != 0)
        {
            result |= KeyModifier.Shift;
        }

        if ((sdlModifiers & (SDL.Constants.SDL_KMOD_LCTRL | SDL.Constants.SDL_KMOD_RCTRL)) != 0)
        {
            result |= KeyModifier.Control;
        }

        if ((sdlModifiers & (SDL.Constants.SDL_KMOD_LALT | SDL.Constants.SDL_KMOD_RALT)) != 0)
        {
            result |= KeyModifier.Alt;
        }

        if ((sdlModifiers & (SDL.Constants.SDL_KMOD_LGUI | SDL.Constants.SDL_KMOD_RGUI)) != 0)
        {
            result |= KeyModifier.Super;
        }

        return result;
    }

    private static bool TryTranslateMouseButton(
        byte sdlButton,
        out MouseButton button
    ) {
        switch (sdlButton)
        {
            case SDL.Constants.SDL_BUTTON_LEFT:
                button = MouseButton.Left;
                return true;
            case SDL.Constants.SDL_BUTTON_RIGHT:
                button = MouseButton.Right;
                return true;
            case SDL.Constants.SDL_BUTTON_MIDDLE:
                button = MouseButton.Middle;
                return true;
            case SDL.Constants.SDL_BUTTON_X1:
                button = MouseButton.XButton1;
                return true;
            case SDL.Constants.SDL_BUTTON_X2:
                button = MouseButton.XButton2;
                return true;
            default:
                button = MouseButton.Left;
                return false;
        }
    }

    private static KeyCode TranslateKey(uint sdlKey)
        => sdlKey switch
    {
        SDL.Constants.SDLK_A => KeyCode.A,
        SDL.Constants.SDLK_B => KeyCode.B,
        SDL.Constants.SDLK_C => KeyCode.C,
        SDL.Constants.SDLK_D => KeyCode.D,
        SDL.Constants.SDLK_E => KeyCode.E,
        SDL.Constants.SDLK_F => KeyCode.F,
        SDL.Constants.SDLK_G => KeyCode.G,
        SDL.Constants.SDLK_H => KeyCode.H,
        SDL.Constants.SDLK_I => KeyCode.I,
        SDL.Constants.SDLK_J => KeyCode.J,
        SDL.Constants.SDLK_K => KeyCode.K,
        SDL.Constants.SDLK_L => KeyCode.L,
        SDL.Constants.SDLK_M => KeyCode.M,
        SDL.Constants.SDLK_N => KeyCode.N,
        SDL.Constants.SDLK_O => KeyCode.O,
        SDL.Constants.SDLK_P => KeyCode.P,
        SDL.Constants.SDLK_Q => KeyCode.Q,
        SDL.Constants.SDLK_R => KeyCode.R,
        SDL.Constants.SDLK_S => KeyCode.S,
        SDL.Constants.SDLK_T => KeyCode.T,
        SDL.Constants.SDLK_U => KeyCode.U,
        SDL.Constants.SDLK_V => KeyCode.V,
        SDL.Constants.SDLK_W => KeyCode.W,
        SDL.Constants.SDLK_X => KeyCode.X,
        SDL.Constants.SDLK_Y => KeyCode.Y,
        SDL.Constants.SDLK_Z => KeyCode.Z,

        SDL.Constants.SDLK_0 => KeyCode.D0,
        SDL.Constants.SDLK_1 => KeyCode.D1,
        SDL.Constants.SDLK_2 => KeyCode.D2,
        SDL.Constants.SDLK_3 => KeyCode.D3,
        SDL.Constants.SDLK_4 => KeyCode.D4,
        SDL.Constants.SDLK_5 => KeyCode.D5,
        SDL.Constants.SDLK_6 => KeyCode.D6,
        SDL.Constants.SDLK_7 => KeyCode.D7,
        SDL.Constants.SDLK_8 => KeyCode.D8,
        SDL.Constants.SDLK_9 => KeyCode.D9,

        SDL.Constants.SDLK_ESCAPE => KeyCode.Escape,
        SDL.Constants.SDLK_SPACE => KeyCode.Space,
        SDL.Constants.SDLK_RETURN => KeyCode.Enter,
        SDL.Constants.SDLK_TAB => KeyCode.Tab,
        SDL.Constants.SDLK_BACKSPACE => KeyCode.Backspace,

        SDL.Constants.SDLK_LEFT => KeyCode.LeftArrow,
        SDL.Constants.SDLK_UP => KeyCode.UpArrow,
        SDL.Constants.SDLK_RIGHT => KeyCode.RightArrow,
        SDL.Constants.SDLK_DOWN => KeyCode.DownArrow,

        SDL.Constants.SDLK_LGUI => KeyCode.LeftSuper,
        SDL.Constants.SDLK_RGUI => KeyCode.RightSuper,
        SDL.Constants.SDLK_LSHIFT => KeyCode.LeftShift,
        SDL.Constants.SDLK_RSHIFT => KeyCode.RightShift,
        SDL.Constants.SDLK_LCTRL => KeyCode.LeftCtrl,
        SDL.Constants.SDLK_RCTRL => KeyCode.RightCtrl,
        SDL.Constants.SDLK_LALT => KeyCode.LeftAlt,
        SDL.Constants.SDLK_RALT => KeyCode.RightAlt,

        SDL.Constants.SDLK_CAPSLOCK => KeyCode.CapsLock,
        SDL.Constants.SDLK_INSERT => KeyCode.Insert,
        SDL.Constants.SDLK_DELETE => KeyCode.Delete,
        SDL.Constants.SDLK_HOME => KeyCode.Home,
        SDL.Constants.SDLK_END => KeyCode.End,
        SDL.Constants.SDLK_PAGEUP => KeyCode.PageUp,
        SDL.Constants.SDLK_PAGEDOWN => KeyCode.PageDown,

        SDL.Constants.SDLK_KP_0 => KeyCode.NumPad0,
        SDL.Constants.SDLK_KP_1 => KeyCode.NumPad1,
        SDL.Constants.SDLK_KP_2 => KeyCode.NumPad2,
        SDL.Constants.SDLK_KP_3 => KeyCode.NumPad3,
        SDL.Constants.SDLK_KP_4 => KeyCode.NumPad4,
        SDL.Constants.SDLK_KP_5 => KeyCode.NumPad5,
        SDL.Constants.SDLK_KP_6 => KeyCode.NumPad6,
        SDL.Constants.SDLK_KP_7 => KeyCode.NumPad7,
        SDL.Constants.SDLK_KP_8 => KeyCode.NumPad8,
        SDL.Constants.SDLK_KP_9 => KeyCode.NumPad9,

        SDL.Constants.SDLK_NUMLOCKCLEAR => KeyCode.NumLock,
        SDL.Constants.SDLK_SCROLLLOCK => KeyCode.ScrollLock,

        SDL.Constants.SDLK_F1 => KeyCode.F1,
        SDL.Constants.SDLK_F2 => KeyCode.F2,
        SDL.Constants.SDLK_F3 => KeyCode.F3,
        SDL.Constants.SDLK_F4 => KeyCode.F4,
        SDL.Constants.SDLK_F5 => KeyCode.F5,
        SDL.Constants.SDLK_F6 => KeyCode.F6,
        SDL.Constants.SDLK_F7 => KeyCode.F7,
        SDL.Constants.SDLK_F8 => KeyCode.F8,
        SDL.Constants.SDLK_F9 => KeyCode.F9,
        SDL.Constants.SDLK_F10 => KeyCode.F10,
        SDL.Constants.SDLK_F11 => KeyCode.F11,
        SDL.Constants.SDLK_F12 => KeyCode.F12,

        SDL.Constants.SDLK_PLUS => KeyCode.Plus,
        SDL.Constants.SDLK_EQUALS => KeyCode.Plus,
        SDL.Constants.SDLK_COMMA => KeyCode.Comma,
        SDL.Constants.SDLK_MINUS => KeyCode.Minus,
        SDL.Constants.SDLK_PERIOD => KeyCode.Period,
        SDL.Constants.SDLK_SLASH => KeyCode.Slash,
        SDL.Constants.SDLK_GRAVE => KeyCode.Tilde,
        SDL.Constants.SDLK_BACKSLASH => KeyCode.Backslash,
        SDL.Constants.SDLK_SEMICOLON => KeyCode.Semicolon,
        SDL.Constants.SDLK_APOSTROPHE => KeyCode.Quote,
        SDL.Constants.SDLK_LEFTBRACKET => KeyCode.LeftBracket,
        SDL.Constants.SDLK_RIGHTBRACKET => KeyCode.RightBracket,
        _ => KeyCode.Unknown
    };

    private static bool TryCreatePendingEventCoalesceKey(
        Event evnt,
        out PendingEventCoalesceKey key
    ) {
        if (evnt is WindowResizeEvent windowEvent)
        {
            key = new PendingEventCoalesceKey(windowEvent.windowID, evnt.GetType());
            return true;
        }

        key = default;
        return false;
    }

    private sealed class ExtensionRegistration(
        Sdl3PlatformApplication application,
        ISdl3ApplicationExtension registered
    ) : IDisposable
    {
        private Sdl3PlatformApplication? m_application = application;

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            if (m_application is null) return;
            m_application.ValidateOwnerThread();
            m_application.m_extensions = m_application.m_extensions.Remove(this);
            m_application = null;
            extension = null;
        }

        internal ISdl3ApplicationExtension? extension { get; private set; } = registered;
    }

    private readonly record struct PendingEventCoalesceKey(
        uint windowID,
        Type eventType
    );
}
