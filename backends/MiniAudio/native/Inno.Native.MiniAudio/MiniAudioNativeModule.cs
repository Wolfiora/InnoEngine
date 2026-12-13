using System;
using System.Threading;
using Inno.Native.LibraryLoading;

namespace Inno.Native.MiniAudio;

/// <summary>
/// Owns the generated MiniAudio bindings for one native lifetime.
/// </summary>
public sealed class MiniAudioNativeModule : IDisposable
{
#if DEBUG
    private const string LIB_NAME = "miniaudio-debug";
#else
    private const string LIB_NAME = "miniaudio-release";
#endif

    private MiniAudioContext? m_context;

    /// <summary>
    /// Opens the configured native module for this owner.
    /// </summary>
    public MiniAudioNativeModule()
    {
#if INNO_RUNTIME_IMPORTS
        m_context = MiniAudioContext.Create();
#elif INNO_STATIC_NATIVE
        m_context = MiniAudioContext.FromStatic();
#else
        var loader = new NativeDllLoader();
        m_context = MiniAudioContext.Load(loader.FindNativeLibrary(LIB_NAME));
#endif
    }

    /// <summary>
    /// Gets the borrowed function table until this module is disposed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The owner has released the native module.
    /// </exception>
    public MiniAudioContext context => m_context ?? throw new ObjectDisposedException(nameof(MiniAudioNativeModule));

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref m_context, null)?.Dispose();
}
