using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Inno.Editor.WindowsX64;

internal sealed unsafe partial class WindowsX64D3D11Device : IDisposable
{
    private const int ENUM_ADAPTER_BY_LUID_SLOT = 26;
    private const int OPEN_SHARED_RESOURCE_SLOT = 48;
    private const int OPEN_SHARED_FENCE_SLOT = 67;
    private const int CREATE_FENCE_SLOT = 68;
    private const int GET_ADAPTER_SLOT = 7;
    private const int GET_ADAPTER_DESC_SLOT = 8;
    private const int GET_ADAPTER_DESC1_SLOT = 10;
    private const int GET_IMMEDIATE_CONTEXT_SLOT = 40;
    private const int COPY_RESOURCE_SLOT = 47;
    private const int FLUSH_SLOT = 111;
    private const int SIGNAL_SLOT = 147;
    private const int WAIT_SLOT = 148;
    private const int CREATE_FENCE_HANDLE_SLOT = 7;
    private const int GET_COMPLETED_VALUE_SLOT = 8;
    private const int SET_EVENT_ON_COMPLETION_SLOT = 9;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_FENCE_FLAG_SHARED = 2;
    private const uint GENERIC_ALL = 0x1000_0000;
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

    private static readonly Guid FACTORY4 = new("1BC6EA02-EF36-464F-BF0C-21CA39E5168A");
    private static readonly Guid ADAPTER1 = new("29038F61-3839-4626-91FD-086879011A05");
    private static readonly Guid DXGI_DEVICE = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid DEVICE5 = new("8FFDE202-A0E7-45DF-9E01-E837801B5EA0");
    private static readonly Guid CONTEXT4 = new("917600DA-F58C-4C33-98D8-3E15B390FA24");
    private static readonly Guid TEXTURE_2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid FENCE = new("AFFDE9D1-1DF7-4BB7-8A34-0F46251DAB80");

    private nint m_device;
    private nint m_context;

    internal WindowsX64D3D11Device(nint device)
    {
        ArgumentOutOfRangeException.ThrowIfZero(device);
        nint context = 0;
        Check(Marshal.QueryInterface(device, in DEVICE5, out m_device), "QueryInterface(ID3D11Device5)");
        try
        {
            ((delegate* unmanaged[Stdcall]<nint, nint*, void>)Method(device, GET_IMMEDIATE_CONTEXT_SLOT))(device, &context);
            Check(Marshal.QueryInterface(context, in CONTEXT4, out m_context), "QueryInterface(ID3D11DeviceContext4)");
            this.adapterID = ReadAdapterID(device);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            Release(ref context);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Release(ref m_context);
        Release(ref m_device);
    }

    internal nint device => m_device;
    internal ulong adapterID { get; }

    internal nint CreateFence()
    {
        Guid interfaceID = FENCE;
        nint result = 0;
        delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int> create = (delegate* unmanaged[Stdcall]<
            nint, ulong, uint, Guid*, nint*, int
        >)
            Method(m_device, CREATE_FENCE_SLOT);
        Check(create(m_device, 0, D3D11_FENCE_FLAG_SHARED, &interfaceID, &result), "ID3D11Device5.CreateFence");
        return result;
    }

    internal nint OpenTexture(nint handle)
        => OpenShared(handle, TEXTURE_2D, OPEN_SHARED_RESOURCE_SLOT, "ID3D11Device1.OpenSharedResource1");

    internal nint OpenFence(nint handle) => OpenShared(handle, FENCE, OPEN_SHARED_FENCE_SLOT, "ID3D11Device5.OpenSharedFence");

    internal void Copy(
        nint destination,
        nint source
    ) {
        delegate* unmanaged[Stdcall]<nint, nint, nint, void> copy = (delegate* unmanaged[Stdcall]<nint, nint, nint, void>)
            Method(m_context, COPY_RESOURCE_SLOT);
        copy(m_context, destination, source);
    }

    internal void Signal(
        nint fence,
        ulong value
    ) => FenceOperation(fence, value, SIGNAL_SLOT, "ID3D11DeviceContext4.Signal");

    internal void Wait(
        nint fence,
        ulong value
    ) => FenceOperation(fence, value, WAIT_SLOT, "ID3D11DeviceContext4.Wait");

    internal void Flush() => ((delegate* unmanaged[Stdcall]<nint, void>)Method(m_context, FLUSH_SLOT))(m_context);

    internal static WindowsX64D3D11Device Create(ulong adapterID)
    {
        ArgumentOutOfRangeException.ThrowIfZero(adapterID);
        Guid factoryID = FACTORY4;
        Guid adapterInterface = ADAPTER1;
        nint factory = 0;
        nint adapter = 0;
        nint device = 0;
        Check(CreateDXGIFactory1(&factoryID, &factory), "CreateDXGIFactory1");
        try
        {
            delegate* unmanaged[Stdcall]<nint, ulong, Guid*, nint*, int> enumerate = (delegate* unmanaged[Stdcall]<
                nint, ulong, Guid*, nint*, int
            >)
                Method(factory, ENUM_ADAPTER_BY_LUID_SLOT);
            Check(enumerate(factory, adapterID, &adapterInterface, &adapter), "IDXGIFactory4.EnumAdapterByLuid");
            delegate* unmanaged[Stdcall]<nint, AdapterDescription1*, int> describe = (delegate* unmanaged[Stdcall]<
                nint, AdapterDescription1*, int
            >)
                Method(adapter, GET_ADAPTER_DESC1_SLOT);
            AdapterDescription1 description = default;
            Check(describe(adapter, &description), "IDXGIAdapter1.GetDesc1");
            if ((description.flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0 || description.adapter.vendorID == 0x1414)
            {
                throw new NotSupportedException("The compositor's DXGI adapter is a Microsoft software or basic render adapter.");
            }
            Check(D3D11CreateDevice(adapter, 0, 0, 0, null, 0, D3D11_SDK_VERSION, &device, null, null), "D3D11CreateDevice");
            return new WindowsX64D3D11Device(device);
        }
        finally
        {
            Release(ref device);
            Release(ref adapter);
            Release(ref factory);
        }
    }

    internal static SafeFileHandle ShareFence(nint fence)
    {
        nint result = 0;
        delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint*, int> create = (delegate* unmanaged[Stdcall]<
            nint, nint, uint, nint, nint*, int
        >)
            Method(fence, CREATE_FENCE_HANDLE_SLOT);
        Check(create(fence, 0, GENERIC_ALL, 0, &result), "ID3D11Fence.CreateSharedHandle");
        return new SafeFileHandle(result, ownsHandle: true);
    }

    internal static ulong ReadFence(nint fence)
        => ((delegate* unmanaged[Stdcall]<nint, ulong>)Method(fence, GET_COMPLETED_VALUE_SLOT))(fence);

    internal static void AwaitFence(
        nint fence,
        ulong value
    ) {
        ulong completed = ReadFence(fence);
        if (completed == ulong.MaxValue)
        {
            throw new InvalidOperationException("The D3D11 device was removed before fence completion.");
        }
        if (completed >= value)
        {
            return;
        }
        using var completion = new AutoResetEvent(false);
        delegate* unmanaged[Stdcall]<nint, ulong, nint, int> notify = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)
            Method(fence, SET_EVENT_ON_COMPLETION_SLOT);
        Check(notify(fence, value, completion.SafeWaitHandle.DangerousGetHandle()), "ID3D11Fence.SetEventOnCompletion");
        bool signaled = completion.WaitOne(TimeSpan.FromSeconds(2));
        completed = ReadFence(fence);
        if (!signaled || completed < value || completed == ulong.MaxValue)
        {
            throw new InvalidOperationException("The D3D11 producer fence did not complete.");
        }
    }

    internal static void Release(ref nint pointer)
    {
        if (pointer != 0)
        {
            _ = Marshal.Release(pointer);
            pointer = 0;
        }
    }

    private nint OpenShared(
        nint handle,
        Guid interfaceID,
        int slot,
        string operation
    ) {
        nint result = 0;
        delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int> open = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)
            Method(m_device, slot);
        Check(open(m_device, handle, &interfaceID, &result), operation);
        return result;
    }

    private void FenceOperation(
        nint fence,
        ulong value,
        int slot,
        string operation
    ) {
        delegate* unmanaged[Stdcall]<nint, nint, ulong, int> submit = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)
            Method(m_context, slot);
        Check(submit(m_context, fence, value), operation);
    }

    private static ulong ReadAdapterID(nint device)
    {
        nint adapter = 0;
        Check(Marshal.QueryInterface(device, in DXGI_DEVICE, out nint dxgi), "QueryInterface(IDXGIDevice)");
        try
        {
            delegate* unmanaged[Stdcall]<nint, nint*, int> readAdapter = (delegate* unmanaged[Stdcall]<nint, nint*, int>)
                Method(dxgi, GET_ADAPTER_SLOT);
            Check(readAdapter(dxgi, &adapter), "IDXGIDevice.GetAdapter");
            delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int> readDescription = (delegate* unmanaged[Stdcall]<
                nint, AdapterDescription*, int
            >)
                Method(adapter, GET_ADAPTER_DESC_SLOT);
            AdapterDescription description = default;
            Check(readDescription(adapter, &description), "IDXGIAdapter.GetDesc");
            return description.adapterID;
        }
        finally
        {
            Release(ref adapter);
            Release(ref dxgi);
        }
    }

    private static nint Method(
        nint pointer,
        int slot
    ) => (*(nint**)pointer)[slot];

    private static void Check(
        int result,
        string operation
    ) {
        if (result < 0)
        {
            throw new COMException($"{operation} failed with HRESULT 0x{result:X8}.", result);
        }
    }

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(
        Guid* interfaceID,
        nint* factory
    );

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(
        nint adapter,
        uint driverType,
        nint software,
        uint flags,
        uint* featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        nint* device,
        uint* featureLevel,
        nint* immediateContext
    );

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        /// <summary>
        /// The adapter name.
        /// </summary>
        public fixed char description[128];

        /// <summary>
        /// The PCI vendor identifier.
        /// </summary>
        public uint vendorID;

        /// <summary>
        /// The PCI device identifier.
        /// </summary>
        public uint deviceID;

        /// <summary>
        /// The PCI subsystem identifier.
        /// </summary>
        public uint subsystemID;

        /// <summary>
        /// The PCI revision identifier.
        /// </summary>
        public uint revision;

        /// <summary>
        /// The dedicated video memory size in bytes.
        /// </summary>
        public nuint dedicatedVideoMemory;

        /// <summary>
        /// The dedicated system memory size in bytes.
        /// </summary>
        public nuint dedicatedSystemMemory;

        /// <summary>
        /// The shared system memory size in bytes.
        /// </summary>
        public nuint sharedSystemMemory;

        /// <summary>
        /// The adapter LUID.
        /// </summary>
        public ulong adapterID;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription1
    {
        /// <summary>
        /// The base DXGI adapter description.
        /// </summary>
        public AdapterDescription adapter;

        /// <summary>
        /// The DXGI adapter flags.
        /// </summary>
        public uint flags;
    }
}
