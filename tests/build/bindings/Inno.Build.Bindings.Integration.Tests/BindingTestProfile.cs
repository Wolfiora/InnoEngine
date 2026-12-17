using BGCS.Configuration;
using Inno.Build.Bindings;

namespace Inno.Build.Bindings.Integration.Tests;

internal sealed class BindingTestProfile(string target = "fixture")
{
    internal NativeBindingGenerator CreateGenerator()
        => new(new NativeBindingProfile(target, new TargetConfiguration { id = "windows-x64-msvc" }));
}
