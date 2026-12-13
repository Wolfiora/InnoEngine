using System;
using Inno.Native.Sdl3;
using Inno.Platform;

namespace Inno.Adapter.Platform.Sdl3;

/// <summary>
/// Implements shared SDL window operations without selecting a system host or registering windows.
/// </summary>
public sealed class Sdl3WindowOperations
{
    private readonly Sdl3NativeModule m_module;
    private readonly int m_ownerThreadID = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Borrows a module for operations on the current platform thread.
    /// </summary>
    /// <param name="module">
    /// The owner of the native bindings for this window lifetime.
    /// </param>
    internal Sdl3WindowOperations(Sdl3NativeModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        m_module = module;
        this.text = new Sdl3NativeText(module.context);
    }

    /// <summary>
    /// Applies a platform hint before SDL initialization.
    /// </summary>
    /// <param name="name">
    /// The SDL hint name.
    /// </param>
    /// <param name="value">
    /// The host-specific setting.
    /// </param>
    public void SetHint(
        string name,
        string value
    ) => _ = api.SetHint(name, value);

    /// <summary>
    /// Reads a borrowed native surface pointer or string from the host's SDL window properties.
    /// </summary>
    /// <param name="windowHandle">
    /// A live SDL window handle.
    /// </param>
    /// <param name="propertyName">
    /// The null-terminated UTF-8 property key defined by the host.
    /// </param>
    /// <param name="stringProperty">
    /// Whether the property contains an SDL string instead of an opaque pointer.
    /// </param>
    /// <returns>
    /// The borrowed address while the window is alive, or zero for a missing property.
    /// </returns>
    public unsafe nint ReadSurfaceProperty(
        nint windowHandle,
        ReadOnlySpan<byte> propertyName,
        bool stringProperty
    ) {
        if (windowHandle == 0)
        {
            throw new ArgumentException("A live SDL window is required.", nameof(windowHandle));
        }
        if (propertyName.IsEmpty || propertyName[^1] != 0)
        {
            throw new ArgumentException("A null-terminated SDL property name is required.", nameof(propertyName));
        }
        SDLContext context = api;
        uint properties = context.Raw.GetWindowProperties((SDLWindow*)windowHandle);
        fixed (byte* name = propertyName)
        {
            return stringProperty
                   ? (nint)context.Raw.GetStringProperty(properties, (sbyte*)name, null)
                   : (nint)context.Raw.GetPointerProperty(properties, (sbyte*)name, null);
        }
    }

    /// <summary>
    /// Creates an SDL window and transfers its native destruction responsibility to the caller.
    /// </summary>
    /// <param name="options">
    /// The title, logical extent, visibility, resizing and pixel density requested by the product.
    /// </param>
    /// <param name="requireOpenGl">
    /// Whether the selected host requires an OpenGL-capable window.
    /// </param>
    /// <returns>
    /// A nonzero opaque SDL handle. Temporary creation properties are always released.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The title is null or the logical extent is not positive.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// SDL could not allocate properties, apply an option or create the window.
    /// </exception>
    public unsafe nint CreateWindow(
        PlatformWindowOptions options,
        bool requireOpenGl
    ) {
        ArgumentNullException.ThrowIfNull(options.title);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.height);
        SDLContext context = api;
        uint properties = context.CreateProperties();
        if (properties == 0)
        {
            throw new InvalidOperationException(text.ReadError() ?? "SDL_CreateProperties failed.");
        }
        try
        {
            if (!context.SetStringProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_TITLE_STRING, options.title)
                || !context.SetNumberProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_WIDTH_NUMBER, options.width)
                || !context.SetNumberProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_HEIGHT_NUMBER, options.height)
                || !context.SetBooleanProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_OPENGL_BOOLEAN, requireOpenGl)
                || !context.SetBooleanProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_HIDDEN_BOOLEAN, !options.visible)
                || !context.SetBooleanProperty(properties, SDL.Constants.SDL_PROP_WINDOW_CREATE_RESIZABLE_BOOLEAN, options.resizable)
                || !context.SetBooleanProperty(
                    properties,
                    SDL.Constants.SDL_PROP_WINDOW_CREATE_HIGH_PIXEL_DENSITY_BOOLEAN,
                    options.highPixelDensity
                )
            ) {
                throw new InvalidOperationException(text.ReadError() ?? "SDL window properties could not be set.");
            }
            SDLWindow* window = context.Raw.CreateWindowWithProperties(properties);
            if (window is null)
            {
                throw new InvalidOperationException(text.ReadError() ?? "SDL window creation failed.");
            }
            return (nint)window;
        }
        finally
        {
            context.DestroyProperties(properties);
        }
    }

    /// <summary>
    /// Reads native focus without registering the window or changing its input state.
    /// </summary>
    /// <param name="windowHandle">
    /// A live SDL window whose owner keeps it alive for this call.
    /// </param>
    /// <returns>
    /// Whether SDL currently reports keyboard focus for this window.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The handle is zero.
    /// </exception>
    public unsafe bool ReadFocus(nint windowHandle)
    {
        if (windowHandle == 0)
        {
            throw new ArgumentException("A live SDL window is required.", nameof(windowHandle));
        }
        return ((SDLWindowFlags)api.Raw.GetWindowFlags((SDLWindow*)windowHandle) & SDLWindowFlags.InputFocus) != 0;
    }

    internal Sdl3NativeText text { get; }

    internal SDLContext api
    {
        get
        {
            if (Environment.CurrentManagedThreadId != m_ownerThreadID)
            {
                throw new InvalidOperationException("SDL window operations must run on the owner thread.");
            }
            return m_module.context;
        }
    }
}
