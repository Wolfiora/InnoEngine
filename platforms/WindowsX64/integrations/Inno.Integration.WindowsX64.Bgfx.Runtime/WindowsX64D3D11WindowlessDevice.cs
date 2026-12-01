using System;
using System.Runtime.InteropServices;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Integration.WindowsX64.Bgfx.Runtime;

/// <summary>
/// Owns a Direct3D 11 device created on an explicitly enumerated hardware DXGI adapter.
/// </summary>
/// <remarks>
/// Software and remote adapters are skipped. The device uses an explicit adapter with an unknown driver type, so neither
/// DXGI nor BGFX can substitute WARP. No window, swap chain or default framebuffer is created. Creation fails explicitly
/// when no hardware adapter supports feature level 10.0 or later.
/// </remarks>
public sealed unsafe class WindowsX64D3D11WindowlessDevice : IBgfxWindowlessDevice
{
    private const uint C_ADAPTER_FLAG_SOFTWARE = 2;
    private const uint C_ADAPTER_FLAG_REMOTE = 1;
    private const uint C_CREATE_BGRA_SUPPORT = 0x20;
    private const uint C_SDK_VERSION = 7;
    private const int C_NOT_FOUND = unchecked((int)0x887A_0002);
    private const int C_INVALID_ARGUMENT = unchecked((int)0x8007_0057);
    private const ushort C_MICROSOFT_VENDOR = 0x1414;
    private const ushort C_BASIC_RENDER_DEVICE = 0x008C;

    private static readonly Guid FACTORY_ID = new("770aae78-f26f-4dba-a829-253c83d1b387");

    private readonly object m_sync = new();
    private nint m_device;

    private WindowsX64D3D11WindowlessDevice(
        nint device,
        ushort vendorID,
        ushort deviceID,
        string description
    ) {
        m_device = device;
        this.vendorID = vendorID;
        this.deviceID = deviceID;
        this.description = description;
    }

    /// <inheritdoc/>
    public GraphicsApi backend => GraphicsApi.direct3D11;

    /// <inheritdoc/>
    public nint nativeDevice
    {
        get
        {
            lock (m_sync)
            {
                return m_device;
            }
        }
    }

    /// <summary>
    /// Gets the PCI vendor identity of the selected hardware adapter.
    /// </summary>
    public ushort vendorID { get; }

    /// <summary>
    /// Gets the PCI device identity of the selected hardware adapter.
    /// </summary>
    public ushort deviceID { get; }

    /// <summary>
    /// Gets the adapter description reported by DXGI.
    /// </summary>
    public string description { get; }

    /// <summary>
    /// Releases this owner's device reference after BGFX shutdown.
    /// </summary>
    public void Dispose()
    {
        lock (m_sync)
        {
            if (m_device == 0)
            {
                return;
            }
            Release(m_device);
            m_device = 0;
        }
    }

    /// <summary>
    /// Creates a device on the first hardware adapter that supports Direct3D feature level 10.0 or later.
    /// </summary>
    /// <returns>
    /// The owned windowless device.
    /// </returns>
    /// <exception cref="PlatformNotSupportedException">
    /// The process is not running on Windows.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// No hardware adapter can create a Direct3D 11 device.
    /// </exception>
    public static WindowsX64D3D11WindowlessDevice Create()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Direct3D 11 windowless devices require Windows.");
        }
        Guid factoryID = FACTORY_ID;
        nint factory;
        ThrowIfFailed(CreateDXGIFactory1(&factoryID, &factory), "CreateDXGIFactory1");
        try
        {
            int lastFailure = C_NOT_FOUND;
            for (uint index = 0; ; index++)
            {
                nint adapter;
                int enumerated = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(factory, 12))(factory, index, &adapter);
                if (enumerated == C_NOT_FOUND)
                {
                    break;
                }
                ThrowIfFailed(enumerated, "IDXGIFactory1.EnumAdapters1");
                try
                {
                    AdapterDescription adapterDescription;
                    ThrowIfFailed(
                        ((delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)Method(adapter, 10))(adapter, &adapterDescription),
                        "IDXGIAdapter1.GetDesc1"
                    );
                    if ((adapterDescription.flags & (C_ADAPTER_FLAG_SOFTWARE | C_ADAPTER_FLAG_REMOTE)) != 0
                        || adapterDescription.vendorID == C_MICROSOFT_VENDOR && adapterDescription.deviceID == C_BASIC_RENDER_DEVICE
                    ) {
                        continue;
                    }
                    int created = CreateDevice(adapter, out nint device);
                    if (created >= 0)
                    {
                        try
                        {
                            var windowlessDevice = new WindowsX64D3D11WindowlessDevice(
                                device,
                                (ushort)adapterDescription.vendorID,
                                (ushort)adapterDescription.deviceID,
                                new string(adapterDescription.description).TrimEnd('\0')
                            );
                            device = 0;
                            return windowlessDevice;
                        }
                        finally
                        {
                            if (device != 0)
                            {
                                Release(device);
                            }
                        }
                    }
                    lastFailure = created;
                }
                finally
                {
                    Release(adapter);
                }
            }
            throw new NotSupportedException(
                $"No hardware DXGI adapter can create a Direct3D 11 device (HRESULT 0x{lastFailure:x8}). Software rendering is not used."
            );
        }
        finally
        {
            Release(factory);
        }
    }

    private static int CreateDevice(
        nint adapter,
        out nint device
    ) {
        // Feature level 11.1 is unknown to older runtimes, which reject the whole list instead of selecting 11.0.
        uint* levels = stackalloc uint[] { 0xB100, 0xB000, 0xA100, 0xA000 };
        int result = TryCreateDevice(adapter, levels, 4, out device);
        return result == C_INVALID_ARGUMENT ? TryCreateDevice(adapter, levels + 1, 3, out device) : result;
    }

    private static int TryCreateDevice(
        nint adapter,
        uint* levels,
        uint levelCount,
        out nint device
    ) {
        nint created;
        nint context;
        uint level;
        // An explicit adapter requires the unknown driver type; DXGI cannot substitute a software driver.
        int result = D3D11CreateDevice(
            adapter,
            0,
            0,
            C_CREATE_BGRA_SUPPORT,
            levels,
            levelCount,
            C_SDK_VERSION,
            &created,
            &level,
            &context
        );
        device = result >= 0 ? created : 0;
        if (result >= 0)
        {
            // BGFX retrieves its own immediate context from the adopted device.
            Release(context);
        }
        return result;
    }

    private static nint Method(
        nint instance,
        int slot
    ) => (*(nint**)instance)[slot];

    private static void Release(nint instance)
        => _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(instance, 2))(instance);

    private static void ThrowIfFailed(
        int result,
        string operation
    ) {
        if (result < 0)
        {
            throw new NotSupportedException($"{operation} failed with HRESULT 0x{result:x8}.");
        }
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(
        Guid* factoryID,
        nint* factory
    );

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint adapter,
        int driverType,
        nint software,
        uint flags,
        uint* featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        nint* device,
        uint* featureLevel,
        nint* immediateContext
    );

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        /// <summary>
        /// Gets the adapter description reported by DXGI.
        /// </summary>
        public fixed char description[128];

        /// <summary>
        /// Gets the adapter's PCI vendor identifier.
        /// </summary>
        public uint vendorID;

        /// <summary>
        /// Gets the adapter's PCI device identifier.
        /// </summary>
        public uint deviceID;

        /// <summary>
        /// Gets the adapter's PCI subsystem identifier.
        /// </summary>
        public uint subsystemID;

        /// <summary>
        /// Gets the adapter's PCI revision identifier.
        /// </summary>
        public uint revision;

        /// <summary>
        /// Gets dedicated video memory in bytes.
        /// </summary>
        public nuint dedicatedVideoMemory;

        /// <summary>
        /// Gets dedicated system memory in bytes.
        /// </summary>
        public nuint dedicatedSystemMemory;

        /// <summary>
        /// Gets shared system memory in bytes.
        /// </summary>
        public nuint sharedSystemMemory;

        /// <summary>
        /// Gets the low part of the adapter's locally unique identifier.
        /// </summary>
        public uint adapterLuidLow;

        /// <summary>
        /// Gets the high part of the adapter's locally unique identifier.
        /// </summary>
        public int adapterLuidHigh;

        /// <summary>
        /// Gets the adapter flags reported by DXGI.
        /// </summary>
        public uint flags;
    }
}
