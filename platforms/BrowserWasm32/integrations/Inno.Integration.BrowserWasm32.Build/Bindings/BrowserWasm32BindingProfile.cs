#if INNO_BINDING_MAINTENANCE
using BGCS.Configuration;
using BGCS.Core;
using BGCS.Core.Targets;
using BGCS.Extension.BrowserWasm;
using Inno.Build.Bindings;
#endif
using Inno.Build.BrowserWasm32;
using Inno.Build.Toolchains;

namespace Inno.Integration.BrowserWasm32.Build;

/// <summary>
/// Owns the target's native ABI, runtime and binding conventions.
/// </summary>
public sealed class BrowserWasm32BindingProfile
{
    /// <summary>
    /// Describes the checked-in target without constructing a generator.
    /// </summary>
    /// <returns>
    /// The registered target contract.
    /// </returns>
    public NativeBindingCatalog CreateCatalog()
        => new(
            BrowserWasm32BuildModule.target.id.value,
            "emscripten-wasm32-emscripten",
            "dotnet.mono-wasm",
            "platforms/BrowserWasm32/integrations/Inno.Integration.BrowserWasm32.Build/Bindings/BrowserWasm32BindingProfile.cs",
            true
        );

#if INNO_BINDING_MAINTENANCE
    /// <summary>
    /// Loads the generation profile for explicit maintenance.
    /// </summary>
    /// <returns>
    /// The target profile including its generation extensions.
    /// </returns>
    public NativeBindingProfile Create()
        => new(
            BrowserWasm32BuildModule.target.id.value,
            new TargetConfiguration { id = "emscripten-wasm32-emscripten" },
            new ManagedRuntimeId("dotnet.mono-wasm"),
            ["platforms/BrowserWasm32/integrations/Inno.Integration.BrowserWasm32.Build/Bindings/BrowserWasm32BindingProfile.cs"],
            static builder => builder.AddPlugin<BrowserWasmPlugin>(),
            BindingImportMode.LibraryImport
        );
#endif
}
