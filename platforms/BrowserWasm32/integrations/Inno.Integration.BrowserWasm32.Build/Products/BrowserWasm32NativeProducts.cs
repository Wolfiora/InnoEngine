using System;
using Inno.Build.Toolchains;
using Inno.Integration.BrowserWasm32.Bgfx;

namespace Inno.Integration.BrowserWasm32.Build;

internal sealed class BrowserWasm32NativeProducts(BrowserWasm32BgfxIntegration bgfx)
{
    private const string INPUT = "platforms/BrowserWasm32/integrations/Inno.Integration.BrowserWasm32.Build/Products/BrowserWasm32NativeProducts.cs";

    internal NativeComponentBuildOptions Options(string component)
    {
        NativeComponentBuildOptions graphics = bgfx.nativeOptions;
        return new(
            NativeLibraryKind.Static,
            component == "bgfx" ? graphics.cmakeArguments : [],
            [INPUT, ..(component == "bgfx" ? graphics.inputPaths : [])],
            bindingLibraryName: component switch
            {
                "bgfx" => "bgfxRelease",
                "sdl3" => "libSDL3",
                "miniaudio" => "libminiaudio",
                "text" => "libinno-text",
                "ui" => "libinno-ui",
                _ => throw new ArgumentException("This component is outside the Browser product closure.", nameof(component))
            }
        );
    }
}
