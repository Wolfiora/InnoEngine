using System;
using System.IO;
using System.Threading;
using Inno.Native.LibraryLoading;

namespace Inno.Native.Bgfx;

/// <summary>
/// Owns the generated BGFX bindings for one renderer generation.
/// </summary>
public sealed class BgfxNativeModule : IDisposable
{
#if DEBUG
    private const string LIB_NAME = "bgfx-shared-lib-debug";
#else
    private const string LIB_NAME = "bgfx-shared-lib-release";
#endif

    private bgfxContext? m_context;

    /// <summary>
    /// Creates the binding context selected for this product's native linkage.
    /// </summary>
    /// <exception cref="FileNotFoundException">
    /// The deployment index or selected dynamic library is missing.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The deployment index is malformed.
    /// </exception>
    /// <exception cref="DllNotFoundException">
    /// The deployed BGFX module cannot be loaded.
    /// </exception>
    public BgfxNativeModule()
    {
#if INNO_RUNTIME_IMPORTS
        m_context = bgfxContext.Create();
#elif INNO_STATIC_NATIVE
        m_context = bgfxContext.FromStatic();
#else
        var loader = new NativeDllLoader();
        m_context = bgfxContext.Load(loader.FindNativeLibrary(LIB_NAME));
#endif
    }

    /// <summary>
    /// Gets the context borrowed by the renderer until it completes shutdown.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The renderer has released this generation.
    /// </exception>
    public bgfxContext context => Volatile.Read(ref m_context) ?? throw new ObjectDisposedException(nameof(BgfxNativeModule));

    /// <summary>
    /// Revokes access and releases the module after the renderer has drained all native calls.
    /// </summary>
    public void Dispose() => Interlocked.Exchange(ref m_context, null)?.Dispose();
}
