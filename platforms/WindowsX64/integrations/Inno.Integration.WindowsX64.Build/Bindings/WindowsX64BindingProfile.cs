using BGCS.Configuration;
using BGCS.Core.Targets;
using Inno.Build.Bindings;
using Inno.Build.WindowsX64;

namespace Inno.Integration.WindowsX64.Build;

internal sealed class WindowsX64BindingProfile
{
    internal NativeBindingProfile Create()
        => new(
            WindowsX64BuildModule.target.id.value,
            new TargetConfiguration { id = "windows-x64-msvc" },
            new ManagedRuntimeId("dotnet.coreclr"),
            ["platforms/WindowsX64/integrations/Inno.Integration.WindowsX64.Build/Bindings/WindowsX64BindingProfile.cs"]
        );
}
