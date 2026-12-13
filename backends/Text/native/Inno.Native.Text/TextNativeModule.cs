using System;
using Inno.Native.LibraryLoading;

namespace Inno.Native.Text;

/// <summary>
/// Owns one generated binding context for the lifetime of a native Text backend.
/// </summary>
public sealed class TextNativeModule : IDisposable
{
#if DEBUG
    internal const string LIB_NAME = "inno-text-debug";
#else
    internal const string LIB_NAME = "inno-text-release";
#endif

    private readonly TextNativeContext m_context;

    /// <summary>
    /// Opens the binding for the selected product linkage.
    /// </summary>
    public TextNativeModule()
    {
#if INNO_RUNTIME_IMPORTS
        m_context = TextNativeContext.Create();
#elif INNO_STATIC_NATIVE
        m_context = TextNativeContext.FromStatic();
#else
        var loader = new NativeDllLoader();
        m_context = TextNativeContext.Load(loader.FindNativeLibrary(LIB_NAME));
#endif
    }

    /// <summary>
    /// Gets the borrowed entry points for this module until disposal.
    /// </summary>
    public TextNativeContext.RawApi raw => m_context.Raw;

    /// <summary>
    /// Releases the binding after the backend has destroyed its native runtime.
    /// </summary>
    public void Dispose() => m_context.Dispose();
}
