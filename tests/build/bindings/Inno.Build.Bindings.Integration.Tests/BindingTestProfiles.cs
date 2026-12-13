using BGCS.Configuration;
using Inno.Build.Bindings;

namespace Inno.Build.Bindings.Integration.Tests;

internal sealed class BindingTestProfiles
{
    private BindingTestProfiles() {}

    internal static NativeBindingGenerator Generator(string target = "fixture")
        => new(new NativeBindingProfile(target, new TargetConfiguration { id = "windows-x64-msvc" }));
}
