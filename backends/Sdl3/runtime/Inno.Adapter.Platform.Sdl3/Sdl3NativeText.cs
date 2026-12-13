using System.Runtime.InteropServices;
using Inno.Native.Sdl3;

namespace Inno.Adapter.Platform.Sdl3;

internal sealed unsafe class Sdl3NativeText(SDLContext api)
{
    // SDL owns these strings; copy them before another call may replace their storage.
    internal string? ReadError() => Marshal.PtrToStringUTF8((nint)api.Raw.GetError());

    internal string? ReadWindowTitle(SDLWindow* window) => Marshal.PtrToStringUTF8((nint)api.Raw.GetWindowTitle(window));
}
