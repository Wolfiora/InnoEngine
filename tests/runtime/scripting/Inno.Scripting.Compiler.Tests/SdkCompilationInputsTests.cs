using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml.Linq;
using Xunit;
using Inno.Build;

namespace Inno.Scripting.Compiler.Tests;

public sealed class SdkCompilationInputsTests
{
    [Fact]
    public void SelectedSdkSuppliesFrameworkSymbolsAndIdeReferences()
    {
        using var fixture = new CompilerFixture();
        string host = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        ScriptCompilationInputs inputs = new SdkScriptCompilationEnvironment(host, fixture.projectRoot).Capture();
        Assert.Contains("NET10_0", inputs.predefinedSymbols);
        Assert.Contains("NET10_0_OR_GREATER", inputs.predefinedSymbols);
        Assert.DoesNotContain("DEBUG", inputs.predefinedSymbols);
        Assert.DoesNotContain("TRACE", inputs.predefinedSymbols);
        Assert.Contains(inputs.frameworkReferences, static path => Path.GetFileName(path) == "System.Runtime.dll");
        Assert.All(inputs.frameworkReferences, static path => Assert.True(File.Exists(path), path));
        Assert.DoesNotContain(inputs.frameworkReferences, static path => Path.GetFileName(path) == "System.Private.CoreLib.dll");
        fixture.Write("FrameworkSymbols.cs", """
            #if !NET10_0 || !NET10_0_OR_GREATER || !INNO_EDITOR || !DEBUG || !TRACE
            #error SDK framework symbols must match runtime and IDE compilation.
            #endif
            public sealed class FrameworkSymbols { }
            """);
        fixture.Rescan();
        Assert.True(fixture.Compile().success);
        fixture.compiler.GenerateProjectFiles();
        string project = File.ReadAllText(Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj"));
        Assert.Contains("ValidateInnoScriptSdk", project, StringComparison.Ordinal);
        Assert.Contains("<DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>", project, StringComparison.Ordinal);
        XDocument projection = XDocument.Parse(project);
        Assert.Equal(
            inputs.predefinedSymbols.Concat(["DEBUG", "INNO_EDITOR", "TRACE"]).Order(StringComparer.Ordinal),
            Assert.Single(projection.Descendants("DefineConstants")).Value.Split(';')
        );
        Assert.Equal(
            inputs.frameworkReferences,
            projection.Descendants("HintPath").Select(static path => path.Value).Where(inputs.frameworkReferences.Contains)
        );
        Assert.Empty(
            Directory.EnumerateFiles(Path.Combine(fixture.projectRoot, "Library", "Scripting"), "*.csproj", SearchOption.AllDirectories)
        );
    }

    [Fact]
    public void ResidentProjectionRetainsSelectedPackageBytesWhenTheRestoreCacheChanges()
    {
        using var fixture = new CompilerFixture(resident: true);
        string feed = Directory.CreateDirectory(Path.Combine(fixture.projectRoot, "Feed")).FullName;
        File.WriteAllText(Path.Combine(fixture.projectRoot, "NuGet.Config"), """
            <configuration>
              <packageSources><clear /><add key="fixture" value="./Feed" /></packageSources>
              <config><add key="globalPackagesFolder" value="./PackageCache" /></config>
            </configuration>
            """);
        string library = typeof(Assert).Assembly.Location;
        using (ZipArchive package = ZipFile.Open(Path.Combine(feed, "Fixture.Selected.1.0.0.nupkg"), ZipArchiveMode.Create))
        {
            _ = package.CreateEntryFromFile(library, "lib/net10.0/xunit.assert.dll");
            using Stream manifest = package.CreateEntry("Fixture.Selected.nuspec").Open();
            manifest.Write("""
                <package><metadata>
                  <id>Fixture.Selected</id><version>1.0.0</version>
                  <authors>InnoEngine tests</authors><description>Selected worker image</description>
                </metadata></package>
                """u8);
        }
        fixture.WriteDefinition(
            new ScriptAssemblyDefinitionAsset(
                "Fixture.Consumer",
                ScriptAssemblyScope.Runtime,
                packageReferences: ["Fixture.Selected@1.0.0"]
            )
        );
        fixture.Write("Consumer.cs", "public static class Consumer { public static void Check() => Xunit.Assert.True(true); }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        int process = Assert.IsType<int>(fixture.compiler.processID);
        string cache = Path.Combine(fixture.projectRoot, "PackageCache");
        string selected = Assert.Single(Directory.EnumerateFiles(cache, "xunit.assert.dll", SearchOption.AllDirectories));
        byte[] image = File.ReadAllBytes(selected);
        File.WriteAllBytes(selected, [0, 1, 2]);

        fixture.compiler.GenerateProjectFiles(first);
        XElement project = XElement.Load(Path.Combine(fixture.projectRoot, "Fixture.Consumer.csproj"));
        XElement hint = Assert.Single(project.Descendants("HintPath"), static path => Path.GetFileName(path.Value) == "xunit.assert.dll");
        Assert.Equal(image, File.ReadAllBytes(hint.Value));
        ScriptCompilationResult corrupt = fixture.Compile();
        Assert.False(corrupt.success);
        Assert.Contains(
            corrupt.diagnostics,
            static diagnostic => diagnostic.message.Contains("changed contents", StringComparison.Ordinal)
        );
        File.WriteAllBytes(selected, image);
        ScriptCompilationResult recovered = fixture.Compile();
        Assert.True(recovered.success, string.Join(Environment.NewLine, recovered.diagnostics));
        Assert.Equal(first.outputDirectory, recovered.outputDirectory);
        Assert.Equal(process, fixture.compiler.processID);
    }

    [Fact]
    public void MissingSelectedSdkDoesNotPublishScriptArtifactsOrRetainEvaluationProjects()
    {
        using var fixture = new CompilerFixture();
        File.WriteAllText(Path.Combine(fixture.projectRoot, "global.json"), """
            { "sdk": { "version": "10.0.999", "rollForward": "disable", "allowPrerelease": false } }
            """);
        fixture.Write("Probe.cs", "public sealed class Probe { }");
        fixture.Rescan();
        Assert.Throws<InvalidOperationException>(() => fixture.Compile());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.projectRoot, "Library"), "*.dll", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.projectRoot, "Library"), "*.csproj", SearchOption.AllDirectories));
    }

    [Fact]
    public void ExistingProviderReevaluatesWhenGlobalJsonChanges()
    {
        using var fixture = new CompilerFixture();
        string host = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        var provider = new SdkScriptCompilationEnvironment(host, fixture.projectRoot);
        ScriptCompilationInputs initial = provider.Capture();
        string config = Path.Combine(fixture.projectRoot, "global.json");
        File.WriteAllText(config, $$$"""
            { "sdk": { "version": "{{{initial.sdkIdentity}}}", "rollForward": "disable" } }
            """);
        ScriptCompilationInputs pinned = provider.Capture();
        Assert.Equal(initial.sdkIdentity, pinned.sdkIdentity);
        Assert.NotEqual(initial.configurationIdentity, pinned.configurationIdentity);
        Assert.Equal(initial.frameworkReferences, pinned.frameworkReferences);
        File.WriteAllText(config, """
            { "sdk": { "version": "10.0.999", "rollForward": "disable", "allowPrerelease": false } }
            """);

        Assert.Throws<InvalidOperationException>(() => provider.Capture());

        File.Delete(config);
        ScriptCompilationInputs recovered = provider.Capture();
        Assert.Equal(initial.sdkIdentity, recovered.sdkIdentity);
        Assert.Equal(initial.configurationIdentity, recovered.configurationIdentity);
        Assert.Equal(initial.predefinedSymbols, recovered.predefinedSymbols);
        Assert.Equal(initial.frameworkReferences, recovered.frameworkReferences);
    }

    [Fact]
    public void ResidentCompilerAndIdeSelectTheSameInheritedConfiguration()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.Write("Probe.cs", "public sealed class Probe { }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success);
        fixture.compiler.GenerateProjectFiles(first);
        string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        string initial = File.ReadAllText(project);
        string config = Path.Combine(fixture.projectRoot, "NuGet.Config");
        File.WriteAllText(config, "<configuration><packageSources><clear /></packageSources></configuration>");
        ScriptCompilationResult changed = fixture.Compile();
        Assert.True(changed.success);
        Assert.NotEqual(first.outputDirectory, changed.outputDirectory);
        fixture.compiler.GenerateProjectFiles(changed);
        Assert.NotEqual(initial, File.ReadAllText(project));
        File.Delete(config);
        Assert.Equal(first.outputDirectory, fixture.Compile().outputDirectory);
        fixture.compiler.GenerateProjectFiles(first);
        Assert.Equal(initial, File.ReadAllText(project));
    }

    [Fact]
    public void ResidentManifestTracksInheritedEnvironmentAndExplicitRestoreConfiguration()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.Write("Probe.cs", "public sealed class Probe { }");
        string config = Path.Combine(fixture.projectRoot, "Selected.Config");
        string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        File.WriteAllText(config, "<configuration />");
        string? previousRestore = Environment.GetEnvironmentVariable("RestoreConfigFile");
        string? previousCustom = Environment.GetEnvironmentVariable("CustomScriptBuildInput");
        try
        {
            Environment.SetEnvironmentVariable("RestoreConfigFile", config);
            Environment.SetEnvironmentVariable("CustomScriptBuildInput", "first-selection");
            ScriptCompilationResult first = fixture.Compile();
            Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
            fixture.compiler.GenerateProjectFiles(first);
            string initial = File.ReadAllText(project);
            int worker = Assert.IsType<int>(fixture.compiler.processID);

            Environment.SetEnvironmentVariable("CustomScriptBuildInput", "second-selection");
            ScriptCompilationResult changed = fixture.Compile();
            Assert.True(changed.success, string.Join(Environment.NewLine, changed.diagnostics));
            Assert.NotEqual(first.outputDirectory, changed.outputDirectory);
            fixture.compiler.GenerateProjectFiles(changed);
            Assert.NotEqual(initial, File.ReadAllText(project));

            File.WriteAllText(config, "<configuration><packageSources><clear /></packageSources></configuration>");
            ScriptCompilationResult edited = fixture.Compile();
            Assert.True(edited.success, string.Join(Environment.NewLine, edited.diagnostics));
            Assert.NotEqual(changed.outputDirectory, edited.outputDirectory);
            fixture.compiler.GenerateProjectFiles(first);
            Assert.Equal(initial, File.ReadAllText(project));
            Assert.Equal(worker, fixture.compiler.processID);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CustomScriptBuildInput", previousCustom);
            Environment.SetEnvironmentVariable("RestoreConfigFile", previousRestore);
        }
    }

    [Fact]
    public void CancelledSdkEvaluationCreatesNoPublishedInputs()
    {
        using var fixture = new CompilerFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        string host = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        var provider = new SdkScriptCompilationEnvironment(host, fixture.projectRoot);
        Assert.ThrowsAny<OperationCanceledException>(() => provider.Capture(cancellation.Token));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.projectRoot, "Library"), "*.csproj", SearchOption.AllDirectories));
    }

    [Fact]
    public void InputContractCopiesCollectionsAndRejectsIncompleteReferences()
    {
        string[] references = [typeof(object).Assembly.Location, typeof(CompilerFixture).Assembly.Location];
        string[] ordered = references.OrderDescending(StringComparer.Ordinal).ToArray();
        references = [.. ordered, ordered[0]];
        string[] symbols = ["NET10_0"];
        var inputs = new ScriptCompilationInputs("10.0.402", references, symbols);
        references[0] = "changed";
        symbols[0] = "CHANGED";
        Assert.Equal(ordered, inputs.frameworkReferences);
        Assert.All(inputs.frameworkReferences, static path => Assert.True(Path.IsPathFullyQualified(path)));
        Assert.Equal("NET10_0", Assert.Single(inputs.predefinedSymbols));
        Assert.Throws<ArgumentException>(() => new ScriptCompilationInputs("10.0.402", [], []));
        Assert.Throws<ArgumentException>(() => new ScriptCompilationInputs("10.0.402", ["relative.dll"], []));
    }
}
