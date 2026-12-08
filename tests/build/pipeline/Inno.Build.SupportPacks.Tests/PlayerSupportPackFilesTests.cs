using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;

namespace Inno.Build.SupportPacks.Tests;

public sealed class PlayerSupportPackFilesTests
{
    [Fact]
    public async Task CompositionInputsUseThePlayerBuildsPlatformQualifiedAnalyzers()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoPlayerComposition", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string C_SDK_SELECTION = "{ \"sdk\": { \"allowPrerelease\": false } }";
            string project = Path.Combine(root, "Player", "Player.csproj");
            string staging = Path.Combine(root, "Staging");
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            File.WriteAllText(Path.Combine(root, "global.json"), C_SDK_SELECTION);
            File.WriteAllText(
                project,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Generators/Inno.Runtime.Generators.csproj"
                                      OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                    <ProjectReference Include="../Generators/Inno.Core.Serialization.Generators.csproj"
                                      OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                  </ItemGroup>
                </Project>
                """
            );
            string generators = Path.Combine(root, "Generators");
            string[] names = ["Inno.Runtime.Generators", "Inno.Core.Serialization.Generators"];
            string normalOutput = Path.Combine(generators, "bin", "Release", "net10.0");
            string platformOutput = Path.Combine(generators, "bin", "x64", "Release", "net10.0");
            Directory.CreateDirectory(normalOutput);
            Directory.CreateDirectory(platformOutput);
            foreach (string name in names)
            {
                File.WriteAllText(
                    Path.Combine(generators, name + ".csproj"),
                    """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>net10.0</TargetFramework>
                      </PropertyGroup>
                    </Project>
                    """
                );
                File.WriteAllText(Path.Combine(normalOutput, name + ".dll"), "AnyCPU " + name);
                File.WriteAllText(Path.Combine(platformOutput, name + ".dll"), "x64 " + name);
            }
            string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
            DotNetSdkDescriptor sdk = await DotNetSdkResolver.ResolveAsync(host, project);
            string[] properties = ["-p:Configuration=Release", "-p:Platform=x64"];
            await ToolchainEnvironment.RunAsync(
                sdk.hostPath,
                [sdk.cliPath, "restore", project, "-v:quiet", "-nodeReuse:false", .. properties],
                root,
                DotNetSdkEnvironment.Create(sdk.hostPath),
                CancellationToken.None
            );

            await PlayerSupportPackFiles.CopyCompositionInputsAsync(
                new PlayerSupportPackBuildContext(root, staging, sdk),
                project,
                staging,
                properties
            );

            foreach (string name in names)
            {
                Assert.Equal("x64 " + name, File.ReadAllText(Path.Combine(staging, "Analyzers", name + ".dll")));
            }
            Assert.Equal(C_SDK_SELECTION, File.ReadAllText(Path.Combine(staging, "global.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
