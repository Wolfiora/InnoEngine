using System;
using System.Runtime.InteropServices;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Microsoft.Win32.SafeHandles;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed unsafe class WindowsX64EditorD3D11Texture : IDisposable
{
    private const uint DXGI_FORMAT_R8G8B8A8_TYPELESS = 27;
    private const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x08;
    private const uint D3D11_BIND_RENDER_TARGET = 0x20;
    private const uint D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX = 0x100;
    private const uint D3D11_RESOURCE_MISC_SHARED_NTHANDLE = 0x800;
    private const uint DXGI_SHARED_RESOURCE_READ_WRITE = 0x8000_0001;
    private const int WAIT_TIMEOUT = 258;
    // ID3D11Device.CreateTexture2D
    private const int CREATE_TEXTURE_2D_SLOT = 5;
    private const int GET_TEXTURE_DESCRIPTION_SLOT = 10;
    // IDXGIResource.GetSharedHandle
    private const int GET_SHARED_HANDLE_SLOT = 8;
    private const int CREATE_SHARED_HANDLE_SLOT = 13;
    // IDXGIKeyedMutex.AcquireSync
    private const int ACQUIRE_SYNC_SLOT = 8;
    // IDXGIKeyedMutex.ReleaseSync
    private const int RELEASE_SYNC_SLOT = 9;
    private static readonly Guid IDXGI_RESOURCE = new("035F3AB4-482E-4E50-B41F-8A7F8BD8960B");
    private static readonly Guid IDXGI_RESOURCE1 = new("30961379-4609-4A41-998E-54FE567EE0C1");
    private static readonly Guid IDXGI_KEYED_MUTEX = new("9D8E1289-D7B3-465F-8126-250E349AF85D");

    private nint m_texture;
    private nint m_mutex;
    private SafeFileHandle? m_ownedSharedHandle;

    internal WindowsX64EditorD3D11Texture(
        nint device,
        RenderTextureDescriptor descriptor,
        bool useNtHandle = false
    ) {
        if (device == 0)
        {
            throw new InvalidOperationException("The D3D11 device is unavailable.");
        }
        var description = new Texture2DDescription
        {
            width = checked((uint)descriptor.width),
            height = checked((uint)descriptor.height),
            mipLevels = 1,
            arraySize = 1,
            // A typeless resource supports BGFX's sRGB view and Avalonia's UNORM import.
            format = descriptor.format == RenderTextureFormat.RGBA8Srgb
                     ? DXGI_FORMAT_R8G8B8A8_TYPELESS
                     : DXGI_FORMAT_R8G8B8A8_UNORM,
            sampleCount = 1,
            bindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET,
            miscFlags = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | (useNtHandle ? D3D11_RESOURCE_MISC_SHARED_NTHANDLE : 0)
        };
        nint address = (*(nint**)device)[CREATE_TEXTURE_2D_SLOT];
        nint texture = 0;
        int result = ((delegate* unmanaged[Stdcall]<nint, Texture2DDescription*, nint, nint*, int>)address)(
            device,
            &description,
            0,
            &texture
        );
        Check(result, "ID3D11Device.CreateTexture2D");
        m_texture = texture;
        try
        {
            Check(Marshal.QueryInterface(texture, in IDXGI_KEYED_MUTEX, out m_mutex), "QueryInterface(IDXGIKeyedMutex)");
            this.sharedHandle = CreateSharedHandle(texture, useNtHandle);
            if (useNtHandle)
            {
                m_ownedSharedHandle = new SafeFileHandle(sharedHandle, ownsHandle: true);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_ownedSharedHandle?.Dispose();
        m_ownedSharedHandle = null;
        if (m_mutex != 0)
        {
            _ = Marshal.Release(m_mutex);
            m_mutex = 0;
        }
        if (m_texture != 0)
        {
            _ = Marshal.Release(m_texture);
            m_texture = 0;
        }
    }

    internal nint texture => m_texture;

    // An NT handle is owned by this texture. A global handle borrows the resource's lifetime.
    internal nint sharedHandle { get; }

    internal bool usesNtHandle => m_ownedSharedHandle is not null;

    internal bool TryAcquire(ulong key) => TryAcquire(m_mutex, key);

    internal void Release(ulong key) => Release(m_mutex, key);

    internal ICompositionImportedGpuImage Import(
        ICompositionGpuInterop interop,
        RenderTextureDescriptor descriptor
    ) => interop.ImportImage(
        new PlatformHandle(
            sharedHandle,
            usesNtHandle
            ? KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle
            : KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle
        ),
        new PlatformGraphicsExternalImageProperties
        {
            Width = descriptor.width,
            Height = descriptor.height,
            Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
            TopLeftOrigin = true
        }
    );

    internal static nint OpenMutex(nint texture)
    {
        Check(Marshal.QueryInterface(texture, in IDXGI_KEYED_MUTEX, out nint mutex), "QueryInterface(IDXGIKeyedMutex)");
        return mutex;
    }

    internal static void ValidateShared(
        nint texture,
        int width,
        int height
    ) {
        Texture2DDescription description = default;
        delegate* unmanaged[Stdcall]<nint, Texture2DDescription*, void> getDescription = (delegate* unmanaged[Stdcall]<
            nint, Texture2DDescription*, void
        >)
            (*(nint**)texture)[GET_TEXTURE_DESCRIPTION_SLOT];
        getDescription(texture, &description);
        if (description.width != width
            || description.height != height
            || description.mipLevels != 1
            || description.arraySize != 1
            || description.sampleCount != 1
            || description.format is not (DXGI_FORMAT_R8G8B8A8_TYPELESS or DXGI_FORMAT_R8G8B8A8_UNORM)
            || (description.miscFlags & D3D11_RESOURCE_MISC_SHARED_NTHANDLE) == 0
        ) {
            throw new NotSupportedException("The opened D3D11 texture does not match the advertised frame.");
        }
    }

    internal static bool TryAcquire(
        nint mutex,
        ulong key
    ) {
        nint address = (*(nint**)mutex)[ACQUIRE_SYNC_SLOT];
        int result = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)address)(mutex, key, 0);
        if (result == WAIT_TIMEOUT)
        {
            return false;
        }
        Check(result, "IDXGIKeyedMutex.AcquireSync");
        return true;
    }

    internal static void Release(
        nint mutex,
        ulong key
    ) {
        nint address = (*(nint**)mutex)[RELEASE_SYNC_SLOT];
        int result = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)address)(mutex, key);
        Check(result, "IDXGIKeyedMutex.ReleaseSync");
    }

    private static nint CreateSharedHandle(
        nint texture,
        bool useNtHandle
    ) {
        Guid interfaceID = useNtHandle ? IDXGI_RESOURCE1 : IDXGI_RESOURCE;
        Check(Marshal.QueryInterface(texture, in interfaceID, out nint resource), "QueryInterface(IDXGIResource)");
        try
        {
            nint handle = 0;
            nint* methods = *(nint**)resource;
            if (useNtHandle)
            {
                delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint*, int> create = (delegate* unmanaged[Stdcall]<
                    nint, nint, uint, nint, nint*, int
                >)
                    methods[CREATE_SHARED_HANDLE_SLOT];
                Check(create(resource, 0, DXGI_SHARED_RESOURCE_READ_WRITE, 0, &handle), "IDXGIResource1.CreateSharedHandle");
            }
            else
            {
                delegate* unmanaged[Stdcall]<nint, nint*, int> get = (delegate* unmanaged[Stdcall]<nint, nint*, int>)
                    methods[GET_SHARED_HANDLE_SLOT];
                Check(get(resource, &handle), "IDXGIResource.GetSharedHandle");
            }
            return handle != 0 ? handle : throw new InvalidOperationException("DXGI returned a null shared texture handle.");
        }
        finally
        {
            _ = Marshal.Release(resource);
        }
    }

    private static void Check(
        int result,
        string operation
    ) {
        // AcquireSync can report an abandoned mutex with a positive wait status.
        if (result != 0)
        {
            throw new COMException($"{operation} failed with status 0x{result:X8}.", result);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDescription
    {
        /// <summary>
        /// Texture width in texels.
        /// </summary>
        public uint width;

        /// <summary>
        /// Texture height in texels.
        /// </summary>
        public uint height;

        /// <summary>
        /// Number of mip levels.
        /// </summary>
        public uint mipLevels;

        /// <summary>
        /// Number of array slices.
        /// </summary>
        public uint arraySize;

        /// <summary>
        /// The underlying DXGI pixel format.
        /// </summary>
        public uint format;

        /// <summary>
        /// Number of samples per pixel.
        /// </summary>
        public uint sampleCount;

        /// <summary>
        /// The multisample quality index.
        /// </summary>
        public uint sampleQuality;

        /// <summary>
        /// The GPU and CPU access profile.
        /// </summary>
        public uint usage;

        /// <summary>
        /// The supported pipeline bindings.
        /// </summary>
        public uint bindFlags;

        /// <summary>
        /// The allowed CPU access modes.
        /// </summary>
        public uint cpuAccessFlags;

        /// <summary>
        /// The texture sharing and synchronization flags.
        /// </summary>
        public uint miscFlags;
    }
}
