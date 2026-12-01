using System;
using System.Runtime.InteropServices;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Integration.MacOSArm64.Bgfx.Runtime;

/// <summary>
/// Owns the selected Metal device used by the windowless BGFX renderer.
/// </summary>
public sealed class MacOSArm64WindowlessMetalDevice : IBgfxWindowlessDevice
{
    private const string C_METAL_FRAMEWORK = "/System/Library/Frameworks/Metal.framework/Metal";
    private const string C_OBJC_RUNTIME = "/usr/lib/libobjc.A.dylib";

    private readonly object m_sync = new();
    private nint m_nativeDevice;

    private MacOSArm64WindowlessMetalDevice(nint nativeDevice)
    {
        m_nativeDevice = nativeDevice;
    }

    /// <summary>
    /// Gets the Metal backend selected by this owner.
    /// </summary>
    public GraphicsApi backend => GraphicsApi.metal;

    /// <inheritdoc/>
    public ushort vendorID => 0x106B;

    /// <summary>
    /// Gets the owned native Metal device passed to BGFX as its explicit renderer context.
    /// </summary>
    public nint nativeDevice
    {
        get
        {
            lock (m_sync)
            {
                return m_nativeDevice;
            }
        }
    }

    /// <summary>
    /// Releases the owned Metal device after its BGFX consumer has shut down.
    /// </summary>
    public void Dispose()
    {
        lock (m_sync)
        {
            if (m_nativeDevice == 0)
            {
                return;
            }
            objc_release(m_nativeDevice);
            m_nativeDevice = 0;
        }
    }

    /// <summary>
    /// Creates the system-selected Metal hardware device or fails when Metal is unavailable.
    /// </summary>
    /// <returns>
    /// An owner that remains alive until BGFX shutdown has completed.
    /// </returns>
    /// <exception cref="PlatformNotSupportedException">
    /// The current operating system is not macOS.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// No Metal device is available.
    /// </exception>
    public static MacOSArm64WindowlessMetalDevice Create()
    {
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("The windowless Metal device is available only on macOS.");
        }

        nint device = MTLCreateSystemDefaultDevice();
        if (device == 0)
        {
            throw new NotSupportedException("No Metal device is available for windowless rendering.");
        }

        return new MacOSArm64WindowlessMetalDevice(device);
    }

    [DllImport(C_METAL_FRAMEWORK, EntryPoint = "MTLCreateSystemDefaultDevice", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint MTLCreateSystemDefaultDevice();

    [DllImport(C_OBJC_RUNTIME, EntryPoint = "objc_release", CallingConvention = CallingConvention.Cdecl)]
    private static extern void objc_release(nint value);
}
