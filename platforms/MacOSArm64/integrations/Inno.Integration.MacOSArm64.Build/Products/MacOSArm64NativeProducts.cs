using Inno.Build.Toolchains;

namespace Inno.Integration.MacOSArm64.Build;

internal static class MacOSArm64NativeProducts
{
    private const string C_INPUT = "platforms/MacOSArm64/integrations/Inno.Integration.MacOSArm64.Build/Products/MacOSArm64NativeProducts.cs";

    internal static NativeComponentBuildOptions Options(string component)
        => new(
            NativeLibraryKind.Shared,
            inputPaths: [C_INPUT],
            bindingIncludeDirectories: component == "bgfx" ? ["extern/bx/include/compat/osx"] : []
        );
}
