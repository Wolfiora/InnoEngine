using Avalonia.Platform;
using Avalonia.Rendering.Composition;

using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal static class WindowsX64CompositionImage
{
    internal static ICompositionImportedGpuImage Import(
        ICompositionGpuInterop interop,
        WindowsX64EditorD3D11Texture native,
        RenderTextureDescriptor descriptor
    ) => interop.ImportImage(
        new PlatformHandle(
            native.sharedHandle,
            native.usesNtHandle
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
}
