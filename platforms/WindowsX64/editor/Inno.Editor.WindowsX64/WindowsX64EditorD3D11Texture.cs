using System;
using System.Runtime.InteropServices;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed unsafe class WindowsX64EditorD3D11Texture : IDisposable
{
    private const uint C_DXGI_FORMAT_R8G8B8A8_TYPELESS = 27;
    private const uint C_DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    private const uint C_D3D11_BIND_SHADER_RESOURCE = 0x08;
    private const uint C_D3D11_BIND_RENDER_TARGET = 0x20;
    private const uint C_D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX = 0x100;
    private const int C_WAIT_TIMEOUT = 258;
    // ID3D11Device.CreateTexture2D
    private const int C_CREATE_TEXTURE_2D_SLOT = 5;
    // IDXGIResource.GetSharedHandle
    private const int C_GET_SHARED_HANDLE_SLOT = 8;
    // IDXGIKeyedMutex.AcquireSync
    private const int C_ACQUIRE_SYNC_SLOT = 8;
    // IDXGIKeyedMutex.ReleaseSync
    private const int C_RELEASE_SYNC_SLOT = 9;
    private static readonly Guid IDXGI_RESOURCE = new("035F3AB4-482E-4E50-B41F-8A7F8BD8960B");
    private static readonly Guid IDXGI_KEYED_MUTEX = new("9D8E1289-D7B3-465F-8126-250E349AF85D");

    private nint m_texture;
    private nint m_mutex;

    internal WindowsX64EditorD3D11Texture(
        nint device,
        RenderTextureDescriptor descriptor
    ) {
        if (device == 0)
        {
            throw new InvalidOperationException("The BGFX D3D11 device is unavailable.");
        }
        var description = new Texture2DDescription
        {
            width = checked((uint)descriptor.width),
            height = checked((uint)descriptor.height),
            mipLevels = 1,
            arraySize = 1,
            // A typeless resource supports BGFX's sRGB view and Avalonia's UNORM import.
            format = descriptor.format == RenderTextureFormat.RGBA8Srgb
                     ? C_DXGI_FORMAT_R8G8B8A8_TYPELESS
                     : C_DXGI_FORMAT_R8G8B8A8_UNORM,
            sampleCount = 1,
            bindFlags = C_D3D11_BIND_SHADER_RESOURCE | C_D3D11_BIND_RENDER_TARGET,
            miscFlags = C_D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX
        };
        nint address = (*(nint**)device)[C_CREATE_TEXTURE_2D_SLOT];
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
            Check(Marshal.QueryInterface(texture, in IDXGI_RESOURCE, out nint resource), "QueryInterface(IDXGIResource)");
            try
            {
                delegate* unmanaged[Stdcall]<nint, nint*, int> getSharedHandle = (delegate* unmanaged[Stdcall]<nint, nint*, int>)
                    (*(nint**)resource)[C_GET_SHARED_HANDLE_SLOT];
                nint handle = 0;
                Check(getSharedHandle(resource, &handle), "IDXGIResource.GetSharedHandle");
                if (handle == 0)
                {
                    throw new InvalidOperationException("DXGI returned a null global shared texture handle.");
                }
                this.sharedHandle = handle;
            }
            finally
            {
                _ = Marshal.Release(resource);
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

    // A legacy DXGI global shared handle is valid for the life of the texture.
    internal nint sharedHandle { get; }

    internal bool TryAcquire(ulong key)
    {
        nint address = (*(nint**)m_mutex)[C_ACQUIRE_SYNC_SLOT];
        int result = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)address)(m_mutex, key, 0);
        if (result == C_WAIT_TIMEOUT)
        {
            return false;
        }
        Check(result, "IDXGIKeyedMutex.AcquireSync");
        return true;
    }

    internal void Release(ulong key)
    {
        nint address = (*(nint**)m_mutex)[C_RELEASE_SYNC_SLOT];
        int result = ((delegate* unmanaged[Stdcall]<nint, ulong, int>)address)(m_mutex, key);
        Check(result, "IDXGIKeyedMutex.ReleaseSync");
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
