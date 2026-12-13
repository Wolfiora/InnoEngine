using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Integration.Tests;

public sealed class DevelopmentAppHostSdkTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    private readonly ProcessDirectoryStore m_directories = new();

    [Fact]
    public async Task DirectAppHostUsesItsLoadedRuntimeBeforeAnUnrelatedPath()
    {
        string executable = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        string host = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", executable));
        Assert.True(File.Exists(host));
        // Process claims belong to the temporary owner, not the verified assembly deployment.
        using ProcessOwnedDirectory owner = await m_directories.CreateAsync(
            Path.Combine(Path.GetTempPath(), "InnoSdkHostFixtures")
        );
        string project = Path.Combine(owner.directory, "SdkHostProbe.csproj");
        Type[] references = [typeof(StandardBuildEnvironment), typeof(BuildCompositionContext), typeof(BuildTargetID)];
        var items = new XElement("ItemGroup");
        foreach (Type reference in references)
        {
            items.Add(
                new XElement(
                    "Reference",
                    new XAttribute("Include", reference.Assembly.GetName().Name!),
                    new XElement("HintPath", reference.Assembly.Location)
                )
            );
        }
        new XDocument(
            new XElement(
                "Project",
                new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement(
                    "PropertyGroup",
                    new XElement("TargetFramework", "net10.0"),
                    new XElement("OutputType", "Exe"),
                    new XElement("ImplicitUsings", "disable"),
                    new XElement("UseAppHost", "true")
                ),
                items
            )
        ).Save(project);
        await File.WriteAllTextAsync(Path.Combine(owner.directory, "Program.cs"), """
            using System;
            using Inno.Build;
            using Inno.Build.Distribution.Standard;
            var environment = new StandardBuildEnvironment();
            Console.Write(environment.Capture(AppContext.BaseDirectory, new BuildTargetID("sdk-probe")).dotnetHost);
            """);
        using var buildOutput = new StringWriter();
        using var buildErrors = new StringWriter();
        try
        {
            await m_toolchainEnvironment.RunAsync(
                host,
                ["build", project, "-nologo", "-nodeReuse:false"],
                owner.directory,
                m_dotNetSdkEnvironment.Create(host),
                buildOutput,
                buildErrors,
                CancellationToken.None
            );
        }
        catch (InvalidOperationException failure)
        {
            throw new InvalidOperationException(buildOutput + Environment.NewLine + buildErrors, failure);
        }
        string output = Path.Combine(owner.directory, "bin", "Debug", "net10.0");
        foreach (string dependency in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
        {
            File.Copy(dependency, Path.Combine(output, Path.GetFileName(dependency)), overwrite: true);
        }
        var environment = new Dictionary<string, string?>
        {
            ["DOTNET_HOST_PATH"] = null,
            ["DOTNET_ROOT"] = Path.GetDirectoryName(host),
            ["PATH"] = owner.directory
        };
        string appHost = Path.Combine(output, OperatingSystem.IsWindows() ? "SdkHostProbe.exe" : "SdkHostProbe");
        string selected = await m_toolchainEnvironment.CaptureOutputAsync(
            appHost,
            [],
            owner.directory,
            environment,
            CancellationToken.None
        );
        Assert.Equal(host, selected.Trim());
    }
}
