using BGCS.Configuration;
using BGCS.Core;
using Inno.Build.Bindings;

namespace Inno.Build.Bindings.Integration.Tests;

internal sealed class BindingTestProfile(string target = "fixture")
{
    internal NativeBindingGenerator CreateGenerator(BindingImportMode? importMode = null)
    {
        // The header-only fixtures select an ABI without inheriting an installed MSVC SDK.
        var configuration = new TargetConfiguration
        {
            id = "windows-x64-msvc",
            settings = new ToolchainConfiguration { compilerPath = "fixture-parser" }
        };
        return new NativeBindingGenerator(new NativeBindingProfile(target, configuration, importMode: importMode));
    }
}
