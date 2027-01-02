#if INNO_BINDING_MAINTENANCE
using BGCS.Configuration;
using BGCS.Core.Targets;
using Inno.Build.Bindings;
#endif
using Inno.Build.MacOSArm64;
using Inno.Build.Toolchains;

namespace Inno.Integration.MacOSArm64.Build;

/// <summary>
/// Owns the target's native ABI, runtime and binding conventions.
/// </summary>
public sealed class MacOSArm64BindingProfile
{
    /// <summary>
    /// Describes the checked-in target without constructing a generator.
    /// </summary>
    /// <returns>
    /// The registered target contract.
    /// </returns>
    public NativeBindingCatalog CreateCatalog()
        => new(
            MacOSArm64BuildModule.target.id.value,
            "macos-arm64-darwin",
            "dotnet.coreclr",
            "platforms/MacOSArm64/integrations/Inno.Integration.MacOSArm64.Build/Bindings/MacOSArm64BindingProfile.cs",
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
            MacOSArm64BuildModule.target.id.value,
            new TargetConfiguration { id = "macos-arm64-darwin" },
            new ManagedRuntimeId("dotnet.coreclr"),
            ["platforms/MacOSArm64/integrations/Inno.Integration.MacOSArm64.Build/Bindings/MacOSArm64BindingProfile.cs"]
        );
#endif
}
