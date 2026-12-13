using System;
using System.Threading;
using Inno.Native.LibraryLoading;

namespace Inno.Native.Sdl3;

/// <summary>
/// Owns the generated SDL bindings for one native lifetime.
/// </summary>
public sealed class Sdl3NativeModule : IDisposable
{
#if DEBUG
    private const string LIB_NAME = "SDL3-debug";
#else
    private const string LIB_NAME = "SDL3-release";
#endif

    private SDLContext? m_context;

    /// <summary>
    /// Opens the configured native module for this owner.
    /// </summary>
    public Sdl3NativeModule()
    {
#if INNO_RUNTIME_IMPORTS
        m_context = SDLContext.Create();
#elif INNO_STATIC_NATIVE
        m_context = SDLContext.FromStatic();
#else
        var loader = new NativeDllLoader();
        m_context = SDLContext.Load(loader.FindNativeLibrary(LIB_NAME));
#endif
    }

    /// <summary>
    /// Gets the borrowed function table until this module is disposed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The owner has released the native module.
    /// </exception>
    public SDLContext context => m_context ?? throw new ObjectDisposedException(nameof(Sdl3NativeModule));

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref m_context, null)?.Dispose();
}
