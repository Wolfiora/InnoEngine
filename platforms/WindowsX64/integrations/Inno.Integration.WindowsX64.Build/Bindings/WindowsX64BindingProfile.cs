#if INNO_BINDING_MAINTENANCE
using BGCS.Configuration;
using BGCS.Core.Targets;
using Inno.Build.Bindings;
#endif
using Inno.Build.Toolchains;
using Inno.Build.WindowsX64;

namespace Inno.Integration.WindowsX64.Build;

/// <summary>
/// Owns the target's native ABI, runtime and binding conventions.
/// </summary>
public sealed class WindowsX64BindingProfile
{
    /// <summary>
    /// Describes the checked-in target without constructing a generator.
    /// </summary>
    /// <returns>
    /// The registered target contract.
    /// </returns>
    public NativeBindingCatalog CreateCatalog()
        => new(
            WindowsX64BuildModule.target.id.value,
            "windows-x64-msvc",
            "dotnet.coreclr",
            "platforms/WindowsX64/integrations/Inno.Integration.WindowsX64.Build/Bindings/WindowsX64BindingProfile.cs",
            false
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
            WindowsX64BuildModule.target.id.value,
            new TargetConfiguration { id = "windows-x64-msvc" },
            new ManagedRuntimeId("dotnet.coreclr"),
            ["platforms/WindowsX64/integrations/Inno.Integration.WindowsX64.Build/Bindings/WindowsX64BindingProfile.cs"]
        );
#endif
}
