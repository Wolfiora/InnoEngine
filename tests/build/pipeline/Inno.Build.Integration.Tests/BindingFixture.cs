using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Inno.Build.Toolchains;

namespace Inno.Build.Integration.Tests;

internal sealed class BindingFixture
{
    internal string WriteReceipt(
        string root,
        string project,
        string target
    ) {
        File.WriteAllText(Path.Combine(root, "InnoEngine.sln"), string.Empty);
        string owner = Path.GetDirectoryName(project)!;
        string output = Path.Combine(owner, "Generated", target);
        string metadata = Path.Combine(owner, "Bindings");
        string definition = Path.Combine(metadata, "bindings.props");
        Directory.CreateDirectory(metadata);
        File.WriteAllText(definition, """
            <Project>
              <PropertyGroup>
                <InnoNativeComponentId>fixture</InnoNativeComponentId>
                <InnoBindingConfig>bindgen.json</InnoBindingConfig>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(metadata, "bindgen.json"), """
            {"library":{"nativeName":"fixture"},"api":{"importMode":"functionTable"}}
            """);
        string generator = Path.Combine(root, "build/bindings/Inno.Build.Bindings");
        Directory.CreateDirectory(generator);
        File.WriteAllText(Path.Combine(generator, "Inno.Build.Bindings.csproj"), "<Project />");
        Directory.CreateDirectory(Path.Combine(root, "build/msbuild"));
        File.WriteAllText(Path.Combine(root, "build/msbuild/Inno.Packages.props"), """
            <Project><InnoBgcsPackageVersion>1</InnoBgcsPackageVersion></Project>
            """);
        string native = Path.Combine(output, "Native");
        Directory.CreateDirectory(native);
        var compilation = new NativeBindingCompilation
        {
            roots = [new NativeBindingSourceRoot("generated", string.Empty, true, true)],
            files = [],
            includeDirectories = [],
            defines = [],
            compilerDefines = [],
            requiredExports = [],
            cxxStandard = 0,
            cStandard = 0,
            staticExportSymbols = [],
            staticExportAbi = string.Empty,
            staticExportNames = []
        };
        File.WriteAllBytes(Path.Combine(native, "compilation.json"), JsonSerializer.SerializeToUtf8Bytes(compilation));
        string relative = Path.GetRelativePath(root, project).Replace('\\', '/');
        var component = new NativeComponentDescriptor(
            "fixture",
            relative,
            relative,
            bindingDefinition: Path.GetRelativePath(root, definition).Replace('\\', '/')
        );
        var catalog = new NativeBindingCatalog(target, "fixture-abi", "fixture-runtime", "profile.cs", false);
        File.WriteAllText(Path.Combine(root, "profile.cs"), "// Fixture profile.");
        catalog.WriteManifest(
            new NativeBuildContext(root, "release"),
            component,
            new NativeComponentBuildOptions(NativeLibraryKind.Shared),
            output,
            CancellationToken.None
        );
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(output, "binding.json"))));
    }
}
