using System;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx;

/// <summary>
/// Owns a platform-selected hardware graphics device that a windowless BGFX device borrows instead of creating its own.
/// </summary>
/// <remarks>
/// The platform validates the adapter before construction, so BGFX does not select a device or retry a software driver.
/// No presentation surface or default framebuffer is supplied. The owning <see cref="BgfxDevice"/> disposes this value
/// after BGFX shutdown.
/// </remarks>
public interface IBgfxWindowlessDevice : IDisposable
{
    /// <summary>
    /// Gets the graphics API of <see cref="nativeDevice"/>.
    /// </summary>
    GraphicsApi backend { get; }

    /// <summary>
    /// Gets the PCI vendor identity of the selected hardware adapter.
    /// </summary>
    ushort vendorID { get; }

    /// <summary>
    /// Gets the borrowed native device pointer passed to BGFX, such as an <c>ID3D11Device</c>.
    /// </summary>
    nint nativeDevice { get; }
}
