using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Build.Toolchains;
using Inno.Plugins;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Testing.Scripting;

namespace Inno.Scripting.Compiler.Tests;

/// <summary>
/// Verifies the language contract shared by authoring compilation and SDK IDE projects.
/// </summary>
public sealed class CSharp14ScriptingTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly DotNetSdkResolver m_dotNetSdkResolver = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new(allowParallelism: false);

    [Fact]
    public void CollectionBoundsFreshGenerationAndAssemblyEntriesTogetherAndRetainsLiveOutputs()
    {
        using var fixture = new CompilerFixture();
        string root = Path.Combine(fixture.projectRoot, "Library", "Artifacts", "ScriptAssemblies");
        string assemblies = Path.Combine(root, ".assemblies");
        string retained = Directory.CreateDirectory(Path.Combine(root, new string('f', 64))).FullName;
        Directory.SetLastWriteTimeUtc(retained, DateTime.UtcNow.AddDays(-8));
        for (int index = 0; index < 1_025; index++)
        {
            Directory.CreateDirectory(Path.Combine(index % 2 == 0 ? root : assemblies, index.ToString("X64")));
        }

        Assert.Equal(2, fixture.compiler.CollectArtifacts([retained]));
        Assert.True(Directory.Exists(retained));
        Assert.Equal(0, fixture.compiler.CollectArtifacts([retained]));
        Assert.Equal(1, fixture.compiler.CollectArtifacts([]));
        Assert.False(Directory.Exists(retained));
    }

    [Fact]
    public void EditingOneMethodReusesOnlyUnchangedSyntaxInTheSameAssembly()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Dependency.cs", "public static class Dependency { public static int Value() => 1; }");
        fixture.Write("Caller.cs", "public static class Caller { public static int Read() => Dependency.Value(); }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));

        fixture.Write("Dependency.cs", "public static class Dependency { public static int Value() => 2; }");
        ScriptCompilationResult second = fixture.Compile();
        Assert.True(second.success, string.Join(Environment.NewLine, second.diagnostics));
        Assert.NotEqual(first.outputDirectory, second.outputDirectory);
        Assert.Equal(2, second.stageTimings.Count(timing => timing.stage.StartsWith("Checking syntax for ", StringComparison.Ordinal)));
        Assert.Single(second.stageTimings, timing => timing.stage.StartsWith("Parsing ", StringComparison.Ordinal));

        fixture.Write("Dependency.cs", "public static class Dependency { public static string Value() => string.Empty; }");
        ScriptCompilationResult broken = fixture.Compile();
        Assert.False(broken.success);
        Assert.Contains(broken.diagnostics, diagnostic => diagnostic.id == "CS0029");

        File.Delete(Path.Combine(fixture.projectRoot, "Assets", "Dependency.cs"));
        ScriptCompilationResult removed = fixture.Compile();
        Assert.False(removed.success);
        Assert.Contains(removed.diagnostics, diagnostic => diagnostic.id == "CS0103");
        fixture.Write("Renamed.cs", "public static class Dependency { public static string Value() => string.Empty; }");
        ScriptCompilationResult renamed = fixture.Compile();
        Assert.False(renamed.success);
        Assert.Single(renamed.stageTimings, timing => timing.stage.StartsWith("Parsing ", StringComparison.Ordinal));
        Assert.Contains(renamed.diagnostics, diagnostic => diagnostic.id == "CS0029");
    }

    [Theory]
    [InlineData("LangVersion", "preview")]
    [InlineData("ImplicitUsings", "enable")]
    [InlineData("DefineConstants", "UNEXPECTED")]
    [InlineData("DisableImplicitConfigurationDefines", "false")]
    public async Task IdeRejectsOverridesOfTheFrozenCompilerContract(
        string property,
        string value
    ) {
        using var fixture = new CompilerFixture();
        fixture.Write("Probe.cs", "public sealed class Probe { }");
        fixture.Rescan();
        fixture.compiler.GenerateProjectFiles();
        string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        string host = Path.GetFullPath(
            Path.Combine(
                RuntimeEnvironment.GetRuntimeDirectory(),
                "..",
                "..",
                "..",
                OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
            )
        );
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveAsync(host, project);
        using var output = new StringWriter();
        using var errors = new StringWriter();
        await Assert.ThrowsAsync<InvalidOperationException>(() => m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [sdk.cliPath, "build", project, "--disable-build-servers", "-m:1", "-nr:false", "-p:" + property + "=" + value],
            fixture.projectRoot,
            m_dotNetSdkEnvironment.Create(sdk.hostPath),
            output,
            errors,
            CancellationToken.None
        ));
        Assert.Contains("IDE compiler input '" + property + "' differs", output.ToString() + errors, StringComparison.Ordinal);
    }

    /// <summary>
    /// Projects installed extension properties and field-backed plugin properties into the IDE contract.
    /// </summary>
    /// <returns>
    /// Completion after both the engine and SDK compile the consumer against the installed source package.
    /// </returns>
    [Fact]
    public async Task InstalledPluginExtensionMembersAreAvailableInIdeReferences()
    {
        using var fixture = new CompilerFixture((
            root,
            serialization
        ) =>
        {
            using FileStream stream = File.Create(Path.Combine(root, "Plugins", "language.iplugin"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            using (Stream manifest = archive.CreateEntry("Plugin.inno").Open())
            {
                manifest.Write(
                    serialization.Serialize(new PluginManifest
                    {
                        pluginId = "tests.csharp14",
                        displayName = "CSharp14 source plugin"
                    })
                );
            }
            using (Stream source = archive.CreateEntry("Assets/PluginLanguage.cs").Open())
            {
                source.Write(
                    Encoding.UTF8.GetBytes("""
                    #if !NET10_0_OR_GREATER || !INNO_EDITOR || !DEBUG || !TRACE
                    #error Plugin metadata must use the authoring manifest symbols.
                    #endif
                    namespace LanguagePlugin;
                    public sealed class Counter
                    {
                        public int count { get; set => field = value; } = 3;
                    }
                    public static class CounterExtensions
                    {
                        extension(Counter counter)
                        {
                            public bool hasCount => counter.count > 0;
                        }
                    }
                    """)
                );
            }
            using Stream metadata = archive.CreateEntry("Assets/PluginLanguage.cs.imeta").Open();
            metadata.Write(
                serialization.Serialize(new ScriptingAssetSourceMeta
                {
                    persistentId = Guid.NewGuid(),
                    sourceKind = (int)AssetSourceKind.File,
                    importerId = "inno.editor.csharp-script"
                })
            );
        });
        fixture.Write("Consumer.cs", """
            using LanguagePlugin;
            public static class Consumer
            {
                public static bool Evaluate() => new Counter().hasCount;
            }
            """);
        ScriptCompilationResult result = fixture.Compile();
        Assert.True(result.success, string.Join(Environment.NewLine, result.diagnostics));
        fixture.compiler.GenerateProjectFiles();
        string projectPath = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveAsync(host, projectPath);
        _ = await BuildIdeAsync(sdk, projectPath, fixture.projectRoot);
    }

    /// <summary>
    /// Compiles property storage, conditional assignment, spans, lambdas and extension properties through both entry points.
    /// </summary>
    /// <returns>
    /// Completion after the SDK has compiled the generated IDE project without analyzer load failures.
    /// </returns>
    [Fact]
    public async Task AuthoringAndIdeAcceptTheSameCSharp14Source()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("LanguageProbe.cs", """
            using System;
            using System.Collections.Generic;
            using InnoEngine.Reflection;
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            [StableTypeID("bf92a310-7446-4a19-81f3-0a02bd32f087")]
            public sealed class LanguageProbe : GameBehavior
            {
                [SerializableProperty]
                public int count
                {
                    get;
                    set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
                } = 3;

                public string genericName => nameof(List<>);
                public void Assign(LanguageProbe? target) => target?.count = count;
                public bool Contains(ReadOnlySpan<int> values) => values.Contains(3);
                public int ApplyRef()
                {
                    RefAction increment = (ref value) => value++;
                    int current = count;
                    increment(ref current);
                    return current;
                }
                private delegate void RefAction(ref int value);
            }

            public static class LanguageProbeExtensions
            {
                extension(LanguageProbe probe)
                {
                    public bool hasCount => probe.count > 0;
                }
            }

            public static class LanguageProbeConsumer
            {
                public static bool Evaluate() => new LanguageProbe().hasCount;
            }
            """);
        fixture.Rescan();
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        ScriptCompilationResult cached = fixture.Compile();
        Assert.True(cached.success);
        Assert.Equal(first.outputDirectory, cached.outputDirectory);
        Assert.Empty(cached.compiledAssemblyNames);
        fixture.Write("LanguageSemantics.cs", """
            using System;
            public static class LanguageSemantics
            {
                private sealed class Value
                {
                    public int count
                    {
                        get;
                        set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
                    } = 3;
                }
                public static bool Evaluate()
                {
                    int receiverCalls = 0;
                    int valueCalls = 0;
                    Value? receiver = null;
                    Value? Receive()
                    {
                        receiverCalls++;
                        return receiver;
                    }
                    int Produce()
                    {
                        valueCalls++;
                        return 7;
                    }
                    Receive()?.count = Produce();
                    if (receiverCalls != 1 || valueCalls != 0) return false;
                    receiver = new Value();
                    if (receiver.count != 3) return false;
                    Receive()?.count = Produce();
                    if (receiverCalls != 2 || valueCalls != 1 || receiver.count != 7) return false;
                    try
                    {
                        receiver.count = -1;
                        return false;
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        return receiver.count == 7;
                    }
                }
            }
            """);
        ScriptCompilationResult semantics = fixture.Compile();
        Assert.True(semantics.success, string.Join(Environment.NewLine, semantics.diagnostics));
        string assemblyPath = Path.Combine(semantics.outputDirectory!, "Inno.GameScripts.dll");
        WeakReference retired = InvokePublicSemantics(assemblyPath);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(retired.IsAlive);
        fixture.compiler.GenerateProjectFiles();
        string projectPath = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        XDocument project = XDocument.Load(projectPath);
        Assert.Equal("net10.0", Assert.Single(project.Descendants("TargetFramework")).Value);
        Assert.Equal("14.0", Assert.Single(project.Descendants("LangVersion")).Value);
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        DotNetSdkDescriptor sdk = await m_dotNetSdkResolver.ResolveAsync(host, projectPath);
        string output = await BuildIdeAsync(sdk, projectPath, fixture.projectRoot);
        Assert.DoesNotContain("CS8032", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Invalidates reference and script artifacts when framework bytes change without changing the public contract.
    /// </summary>
    /// <param name="resident">
    /// Whether to send the selected references through the resident worker.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameworkContentChangesSelectNewArtifacts(bool resident)
    {
        var environment = new MutableCompilationEnvironment();
        using var fixture = new CompilerFixture(compilationEnvironment: environment, resident: resident);
        fixture.Write("Counter.cs", "public sealed class Counter { public int count { get; set; } }");
        fixture.Rescan();
        string host = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        ScriptCompilationInputs selected = new SdkScriptCompilationEnvironment(host, fixture.projectRoot).Capture();
        string destination = Path.Combine(fixture.projectRoot, "Framework");
        Directory.CreateDirectory(destination);
        foreach (string path in selected.frameworkReferences)
        {
            File.Copy(path, Path.Combine(destination, Path.GetFileName(path)));
        }
        environment.inputs = new ScriptCompilationInputs(
            selected.sdkIdentity,
            Directory.EnumerateFiles(destination, "*.dll").OrderDescending(StringComparer.Ordinal),
            selected.predefinedSymbols
        );
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        string referenceRoot = Path.Combine(fixture.projectRoot, "Library", "ScriptApi", "Runtime");
        string[] references = Directory.GetDirectories(referenceRoot);
        fixture.compiler.GenerateProjectFiles(first);
        string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        string original = File.ReadAllText(project);
        Assert.Equal(
            environment.inputs.frameworkReferences,
            XDocument.Parse(original)
                .Descendants("HintPath")
                .Select(static path => path.Value)
                .Where(path => Path.GetDirectoryName(path) == destination)
        );
        using (var changed = new FileStream(Path.Combine(destination, "System.Runtime.dll"), FileMode.Append))
        {
            changed.WriteByte(0);
        }
        InvalidDataException rejected = Assert.Throws<InvalidDataException>(() => fixture.compiler.GenerateProjectFiles(first));
        Assert.Contains("System.Runtime.dll", rejected.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(project));
        ScriptCompilationResult second = fixture.Compile();
        Assert.True(second.success, string.Join(Environment.NewLine, second.diagnostics));
        Assert.NotEqual(first.outputDirectory, second.outputDirectory);
        Assert.NotEmpty(second.compiledAssemblyNames);
        Assert.NotEmpty(Directory.GetDirectories(referenceRoot).Except(references));
        fixture.compiler.GenerateProjectFiles(second);
        Assert.NotEqual(original, File.ReadAllText(project));
    }

    /// <summary>
    /// Refreshes projected documentation after a same-length XML change without relying on timestamps.
    /// </summary>
    [Fact]
    public void SourceDocumentationContentSelectsANewReferenceGeneration()
    {
        // This suite is serial. Only its own deployed XML sidecar is changed, and it is restored on failure.
        string source = Path.ChangeExtension(typeof(SceneManager).Assembly.Location, ".xml");
        Assert.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase);
        byte[] original = File.ReadAllBytes(source);
        DateTime timestamp = File.GetLastWriteTimeUtc(source);
        using var fixture = new CompilerFixture();
        fixture.Rescan();
        try
        {
            XDocument document = XDocument.Parse(Encoding.UTF8.GetString(original));
            XElement member = document.Root!.Element("members")!
                .Elements("member")
                .Single(value => (string?)value.Attribute("name") == "T:Inno.Scene.SceneManager");
            member.SetElementValue("summary", "Documentation generation Alpha.");
            document.Save(source);
            fixture.compiler.GenerateProjectFiles();
            string first = ReferenceDocumentation();
            byte[] frozen = File.ReadAllBytes(first);
            string changed = File.ReadAllText(source).Replace("generation Alpha.", "generation Bravo.", StringComparison.Ordinal);
            long length = new FileInfo(source).Length;
            File.WriteAllText(source, changed, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Assert.Equal(length, new FileInfo(source).Length);
            File.SetLastWriteTimeUtc(source, timestamp);
            fixture.compiler.GenerateProjectFiles();
            string second = ReferenceDocumentation();
            Assert.NotEqual(first, second);
            Assert.Contains("generation Bravo.", File.ReadAllText(second), StringComparison.Ordinal);
            Assert.Equal(frozen, File.ReadAllBytes(first));
            XElement origin = XDocument.Load(second).Root!.Element("provenance")!
                .Elements("type")
                .Single(value => (string?)value.Attribute("source") == "T:Inno.Scene.SceneManager");
            Assert.Equal("T:InnoEngine.Scene.SceneManager", (string?)origin.Attribute("id"));
        }
        finally
        {
            File.WriteAllBytes(source, original);
            File.SetLastWriteTimeUtc(source, timestamp);
        }

        string ReferenceDocumentation()
        {
            string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
            XElement reference = XDocument.Load(project)
                .Descendants("Reference")
                .Single(value => (string?)value.Attribute("Include") == "Inno.ScriptApi.Runtime");
            return Path.ChangeExtension(Path.GetFullPath(reference.Element("HintPath")!.Value, fixture.projectRoot), ".xml");
        }
    }

    private static async Task<string> BuildIdeAsync(
        DotNetSdkDescriptor sdk,
        string project,
        string directory
    ) {
        var dotNetSdkEnvironment = new DotNetSdkEnvironment();
        var toolchainEnvironment = new ToolchainEnvironment(allowParallelism: false);
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            await toolchainEnvironment.RunAsync(
                sdk.hostPath,
                [sdk.cliPath, "build", project, "--disable-build-servers", "-m:1", "-nr:false", "-v:quiet"],
                directory,
                dotNetSdkEnvironment.Create(sdk.hostPath),
                output,
                errors,
                CancellationToken.None
            );
            return output.ToString();
        }
        catch (InvalidOperationException failure)
        {
            throw new InvalidOperationException(output + Environment.NewLine + errors, failure);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InvokePublicSemantics(string assemblyPath)
    {
        var lifetime = new AssemblyLoadContext("csharp14-semantics", isCollectible: true);
        var retired = new WeakReference(lifetime);
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
            Assembly assembly = lifetime.LoadFromStream(stream);
            Func<bool> evaluate = assembly.GetType("LanguageSemantics", throwOnError: true)!
                .GetMethod("Evaluate", BindingFlags.Public | BindingFlags.Static)!
                .CreateDelegate<Func<bool>>();
            Assert.True(evaluate());
        }
        finally
        {
            lifetime.Unload();
        }
        return retired;
    }

    private sealed class MutableCompilationEnvironment : IScriptCompilationEnvironmentProvider
    {
        public ScriptCompilationInputs Capture(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return inputs;
        }

        internal ScriptCompilationInputs inputs { get; set; } = null!;
    }
}
