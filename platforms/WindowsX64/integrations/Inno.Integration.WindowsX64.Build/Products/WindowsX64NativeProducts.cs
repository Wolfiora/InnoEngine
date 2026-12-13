using Inno.Build.Toolchains;

namespace Inno.Integration.WindowsX64.Build;

internal sealed class WindowsX64NativeProducts
{
    private const string INPUT = "platforms/WindowsX64/integrations/Inno.Integration.WindowsX64.Build/Products/WindowsX64NativeProducts.cs";

    internal NativeComponentBuildOptions Options(string component)
        => new(NativeLibraryKind.Shared, inputPaths: [INPUT]);
}
