using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Inno.Assets;
using Inno.Build;
using Inno.Core.Serialization;
using Inno.Plugins;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.Testing.Scripting;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptDeploymentInputTests : ScriptingPipelineFixture
{
    [Fact]
    public async Task PackageSnapshotSurvivesProviderRecreationAndRecoversFromCorruption()
    {
        string root = m_fixture.projectRoot;
        string feed = Path.Combine(root, "Packages");
        Directory.CreateDirectory(feed);
        ConfigurePackageFeed(root, feed);
        _ = CreatePackage(feed, "Fixture.Persistent", "1.0.0", "public sealed class PersistentPackage { }");
        string runtime = Path.Combine(root, "Assets", "Runtime");
        Directory.CreateDirectory(runtime);
        WritePackageDefinition(runtime, "Fixture.PersistentScripts", ScriptAssemblyScope.Runtime, "Fixture.Persistent@1.0.0");
        m_fixture.Write("Runtime/PersistentScript.cs", "public sealed class PersistentScript { public PersistentPackage? package; }");
        ScriptCompilationResult resolved = m_fixture.Compile();
        Assert.True(resolved.success, FormatDiagnostics(resolved));

        string dotnetHost = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        string directory = Path.Combine(root, "Library", "Scripting", "PackageSnapshots");
        string archive = Assert.Single(Directory.EnumerateFiles(directory, "*.snapshot"));
        byte[] originalArchive = File.ReadAllBytes(archive);
        File.SetLastWriteTimeUtc(archive, DateTime.UnixEpoch.AddDays(1));
        DateTime originalStamp = File.GetLastWriteTimeUtc(archive);

        ScriptCompiler reopened = m_fixture.CreateCompiler(new SdkScriptCompilationEnvironment(dotnetHost, root));
        ScriptCompilationResult cached = await reopened.CompileAuthoringGenerationAsync();
        Assert.True(cached.success, FormatDiagnostics(cached));
        Assert.Equal(resolved.outputDirectory, cached.outputDirectory);
        Assert.Equal(originalStamp, File.GetLastWriteTimeUtc(archive));

        byte[] damagedArchive = (byte[])originalArchive.Clone();
        damagedArchive[^1] ^= 1;
        File.WriteAllBytes(archive, damagedArchive);
        ScriptCompilationResult repairedImage = await reopened.CompileAuthoringGenerationAsync();
        Assert.True(repairedImage.success, FormatDiagnostics(repairedImage));
        Assert.Equal(resolved.outputDirectory, repairedImage.outputDirectory);
        Assert.Equal(originalArchive, File.ReadAllBytes(archive));

        File.WriteAllText(archive, "interrupted package snapshot");
        ScriptCompilationResult repaired = await reopened.CompileAuthoringGenerationAsync();
        Assert.True(repaired.success, FormatDiagnostics(repaired));
        Assert.Equal(resolved.outputDirectory, repaired.outputDirectory);
        Assert.Equal(archive, Assert.Single(Directory.EnumerateFiles(directory, "*.snapshot")));
        Assert.Equal(originalArchive, File.ReadAllBytes(archive));

        DateTime stamp = DateTime.UtcNow.AddHours(-1);
        for (int index = 0; index < 18; index++)
        {
            string path = Path.Combine(directory, index.ToString("x64") + ".snapshot");
            using (FileStream pressure = File.Create(path))
            {
                pressure.SetLength(index < 4 ? 128L * 1024 * 1024 : 1);
            }
            File.SetLastWriteTimeUtc(path, stamp);
        }
        File.WriteAllText(archive, "interrupted package snapshot");
        ScriptCompilationResult pressured = await reopened.CompileAuthoringGenerationAsync();
        Assert.True(pressured.success, FormatDiagnostics(pressured));
        FileInfo[] retained = new DirectoryInfo(directory).GetFiles("*.snapshot");
        Assert.Equal(16, retained.Length);
        Assert.True(retained.Sum(static file => file.Length) <= 512L * 1024 * 1024);
        Assert.False(File.Exists(Path.Combine(directory, 3.ToString("x64") + ".snapshot")));
        Assert.True(File.Exists(Path.Combine(directory, 15.ToString("x64") + ".snapshot")));
        Assert.False(File.Exists(Path.Combine(directory, 16.ToString("x64") + ".snapshot")));
        Assert.Equal(originalArchive, File.ReadAllBytes(archive));
    }

    [Fact]
    public async Task AuthoringCompilesTheCapturedPackageBytesAfterTheSdkCacheChanges()
    {
        string root = m_fixture.projectRoot;
        string feed = Path.Combine(root, "Packages");
        Directory.CreateDirectory(feed);
        ConfigurePackageFeed(root, feed);
        _ = CreatePackage(feed, "Fixture.Frozen", "1.0.0", "public sealed class FrozenPackage { }");
        string runtime = Path.Combine(root, "Assets", "Runtime");
        Directory.CreateDirectory(runtime);
        WritePackageDefinition(runtime, "Fixture.FrozenScripts", ScriptAssemblyScope.Runtime, "Fixture.Frozen@1.0.0");
        m_fixture.Write("Runtime/FrozenScript.cs", "public sealed class FrozenScript { public FrozenPackage? package; }");
        m_fixture.Rescan();
        byte[]? resolvedImage = null;
        var environment = new ObservedPackageEnvironment(
            m_fixture.compilationEnvironment,
            () =>
            {
                string cached = Assert.Single(
                    Directory.EnumerateFiles(Path.Combine(root, "PackageCache"), "Fixture.Frozen.dll", SearchOption.AllDirectories)
                );
                resolvedImage = File.ReadAllBytes(cached);
                File.WriteAllBytes(cached, [0, 0, 0]);
            }
        );
        ScriptCompiler compiler = m_fixture.CreateCompiler(environment);

        ScriptCompilationResult result = await compiler.CompileAuthoringGenerationAsync();

        Assert.True(result.success, FormatDiagnostics(result));
        Assert.NotNull(resolvedImage);
        string installed = Assert.Single(result.runtimeAssemblyPaths, static path => Path.GetFileName(path) == "Fixture.Frozen.dll");
        Assert.Equal(resolvedImage, File.ReadAllBytes(installed));
        compiler.GenerateProjectFiles(result);
        XElement project = XElement.Load(Path.Combine(root, "Fixture.FrozenScripts.csproj"));
        XElement package = Assert.Single(
            project.Descendants("Reference"),
            element => (string?)element.Attribute("Include") == "Fixture.Frozen"
        );
        string hintPath = Assert.IsType<string>((string?)package.Element("HintPath"));
        Assert.StartsWith(Path.Combine(root, "Library", "IDE", "References", "Packages"), hintPath, StringComparison.Ordinal);
        Assert.Equal(resolvedImage, File.ReadAllBytes(hintPath));
    }

    [Fact]
    public void SuccessfulAuthoringResultProjectsResolvedPackagesWhenRestoreInputsChange()
    {
        string feed = Path.Combine(m_fixture.projectRoot, "Packages");
        Directory.CreateDirectory(feed);
        ConfigurePackageFeed(m_fixture.projectRoot, feed);
        _ = CreatePackage(feed, "Fixture.Projection", "1.0.0", "public static class PackageValue { public const int next = 7; }");
        string runtime = Path.Combine(m_fixture.projectRoot, "Assets", "Runtime");
        Directory.CreateDirectory(runtime);
        WritePackageDefinition(runtime, "Fixture.ProjectionScripts", ScriptAssemblyScope.Runtime, "Fixture.Projection@1.0.0");
        m_fixture.Write("Runtime/PackageScript.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class PackageScript : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = PackageValue.next;
            }
            """);
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();

        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        int? authoringProcessID = reload.authoring.processID;
        string packageCache = Path.Combine(m_fixture.projectRoot, "PackageCache");
        string dependency = Assert.Single(
            Directory.EnumerateFiles(packageCache, "Fixture.Projection.dll", SearchOption.AllDirectories)
        );
        string emptyFeed = Path.Combine(m_fixture.projectRoot, "EmptyFeed");
        Directory.CreateDirectory(emptyFeed);
        ConfigurePackageFeed(m_fixture.projectRoot, emptyFeed, "./EmptyPackageCache");

        reload.GenerateProjectFiles(first);

        XElement project = XElement.Load(Path.Combine(m_fixture.projectRoot, "Fixture.ProjectionScripts.csproj"));
        XElement reference = Assert.Single(
            project.Descendants("Reference"),
            element => (string?)element.Attribute("Include") == "Fixture.Projection"
        );
        string hintPath = Assert.IsType<string>((string?)reference.Element("HintPath"));
        Assert.Equal(File.ReadAllBytes(dependency), File.ReadAllBytes(hintPath));
        Assert.Empty(project.Descendants("PackageReference"));
        m_fixture.Write("Runtime/PackageScript.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class PackageScript : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = PackageValue.next + 1;
            }
            """);
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        if (Environment.GetEnvironmentVariable("INNO_JOB_QUOTA") == "1")
        {
            Assert.Contains("requested 1, available 0, capacity 1; holders:", FormatDiagnostics(failed), StringComparison.Ordinal);
            Assert.Equal(authoringProcessID, reload.authoring.processID);
            Assert.False(reload.ApplyPendingReload());
            AssertActiveVersion(reload, m_fixture, "PackageScript", 7);
            return;
        }
        Assert.Contains("NU1101", FormatDiagnostics(failed), StringComparison.Ordinal);
        Assert.False(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "PackageScript", 7);

        ConfigurePackageFeed(m_fixture.projectRoot, feed);
        ScriptCompilationResult recovered = m_fixture.CompilePending(reload);
        Assert.True(recovered.success, FormatDiagnostics(recovered));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);

        byte[] packageBytes = File.ReadAllBytes(dependency);
        File.WriteAllBytes(dependency, [0, 0, 0]);
        ScriptCompilationResult corrupt = m_fixture.CompilePending(reload);
        Assert.False(corrupt.success);
        Assert.Contains("changed contents", FormatDiagnostics(corrupt), StringComparison.Ordinal);
        Assert.False(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "PackageScript", 8);

        File.WriteAllBytes(dependency, packageBytes);
        ScriptCompilationResult repaired = m_fixture.CompilePending(reload);
        Assert.True(repaired.success, FormatDiagnostics(repaired));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("ProcessIsolation", "Required")]
    public void ResidentWorkerCannotBlockReplacementOfLiveAuthoring(bool compilerWorker)
    {
        using var fixture = new ScriptingFixture(useCompilerWorker: compilerWorker);
        string feed = Path.Combine(fixture.projectRoot, "EmptyFeed");
        Directory.CreateDirectory(feed);
        ConfigurePackageFeed(fixture.projectRoot, feed);
        fixture.Write("Runtime/PackageScript.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class PackageScript : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = 7;
            }
            """);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        fixture.compiler.Prewarm();
        reload.Start();
        ScriptCompilationResult first = CompilePending();
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        int authoring = Assert.IsType<int>(reload.authoring.processID);
        string? capacity = Environment.GetEnvironmentVariable("INNO_JOB_QUOTA");
        using var execution = new PreviewExecutionProject(fixture);
        var identity = new ScriptExecutionIdentity(typeof(AuthoringTestHost).Module.ModuleVersionId, Guid.NewGuid(), 1);
        if (!compilerWorker && capacity != "1")
        {
            Assert.True(AwaitOnOwnerThread(execution.supervisor.StageCompilationAsync(identity, fixture.projectRoot, first).AsTask()));
            Assert.True(execution.supervisor.TryPublish(identity, null));
        }
        else if (capacity == "1")
        {
            Assert.Null(fixture.compiler.processID);
        }
        else
        {
            Assert.IsType<int>(fixture.compiler.processID);
        }

        WritePackageDefinition(
            Path.Combine(fixture.projectRoot, "Assets", "Runtime"),
            "Fixture.Replacement",
            ScriptAssemblyScope.Runtime,
            "Fixture.Missing@1.0.0"
        );
        ScriptCompilationResult failed = CompilePending();
        Assert.False(failed.success);
        Assert.Contains(
            capacity is "1" or "2" ? $"requested 1, available 0, capacity {capacity}; holders:" : "NU1101",
            FormatDiagnostics(failed),
            StringComparison.Ordinal
        );
        Assert.False(reload.ApplyPendingReload());
        Assert.Equal(authoring, reload.authoring.processID);
        AssertActiveVersion(reload, fixture, "PackageScript", 7);
        if (!compilerWorker && capacity != "1")
        {
            Assert.True(execution.supervisor.HasAuthority(identity));
        }

        ScriptCompilationResult CompilePending()
        {
            fixture.Rescan();
            reload.RecompileScripting();
            Assert.True(reload.TryCompilePending(out Task<ScriptCompilationResult>? compilation));
            return AwaitOnOwnerThread(compilation!);
        }

        TResult AwaitOnOwnerThread<TResult>(Task<TResult> task)
        {
            Assert.True(SpinWait.SpinUntil(() => task.IsCompleted, TimeSpan.FromSeconds(30)));
            return task.GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void SdkPackagesLoadTransitivelyAndFailedRestorePreservesTheActiveGeneration()
    {
        string runtime = Path.Combine(m_fixture.projectRoot, "Assets", "Runtime");
        string editor = Path.Combine(m_fixture.projectRoot, "Assets", "Editor");
        string feed = Path.Combine(m_fixture.projectRoot, "Packages");
        Directory.CreateDirectory(runtime);
        Directory.CreateDirectory(editor);
        Directory.CreateDirectory(feed);
        ConfigurePackageFeed(m_fixture.projectRoot, feed);

        string leaf = CreatePackage(feed, "Fixture.Leaf", "1.0.0", "public static class Leaf { public static int Value => 7; }");
        _ = CreatePackage(feed, "Fixture.Leaf", "2.0.0", "public static class Leaf { public static int Value => 8; }");
        _ = CreatePackage(
            feed,
            "Fixture.Root",
            "1.0.0",
            "public static class Root { public static int Value => Leaf.Value; }",
            leaf,
            new XElement("dependency", new XAttribute("id", "Fixture.Leaf"), new XAttribute("version", "[1.0.0]"))
        );
        _ = CreatePackage(feed, "Fixture.Editor", "1.0.0", "public static class EditorPackage { public static int Value => 13; }");
        WritePackageDefinition(runtime, "Fixture.RuntimeScripts", ScriptAssemblyScope.Runtime, "Fixture.Root@1.0.0");
        WritePackageDefinition(editor, "Fixture.EditorScripts", ScriptAssemblyScope.Editor, "Fixture.Editor@1.0.0");
        m_fixture.Write("Runtime/NuGetBehavior.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class NuGetBehavior : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = Root.Value;
            }
            """);
        m_fixture.Write("Editor/NuGetView.editor.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class NuGetView : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = EditorPackage.Value;
            }
            """);

        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "NuGetBehavior", 7);
        AssertActiveVersion(reload, m_fixture, "NuGetView", 13);

        ScriptCompilationResult player = m_fixture.CompileRuntimeDeployment();
        Assert.True(player.success, FormatDiagnostics(player));
        Assert.Contains(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == "Fixture.Root.dll");
        Assert.Contains(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == "Fixture.Leaf.dll");
        Assert.DoesNotContain(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == "Fixture.Editor.dll");

        WritePackageDefinition(runtime, "Fixture.RuntimeScripts", ScriptAssemblyScope.Runtime, "Fixture.Root@1.0.0", "Fixture.Leaf@2.0.0");
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        Assert.Contains(failed.diagnostics, static diagnostic => (
            diagnostic.id == "INNO2014" && diagnostic.message.Contains("NU1608", StringComparison.Ordinal)
        ));
        Assert.False(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "NuGetBehavior", 7);
    }

    [Fact]
    public void WarmCompilerRebindsManagedMetadataAtTheSamePath()
    {
        string runtime = Directory.CreateDirectory(Path.Combine(m_fixture.projectRoot, "Assets", "Runtime")).FullName;
        string library = Path.Combine(runtime, "Fixture.Library.dll");
        WriteAssembly(library, "public static class Library { public static int Value => 7; }");
        WriteDefinition(runtime, "Consumer", ScriptAssemblyScope.Runtime, Path.GetFileName(library));
        m_fixture.Write("Runtime/Caller.cs", "public static class Caller { public static int Read() => Library.Value; }");
        ScriptCompilationResult first = m_fixture.Compile();
        Assert.True(first.success, FormatDiagnostics(first));

        m_fixture.Write("Runtime/Caller.cs", "public static class Caller { public static int Read() => Library.Value + 1; }");
        ScriptCompilationResult edited = m_fixture.Compile();
        Assert.True(edited.success, FormatDiagnostics(edited));
        Assert.Contains("Consumer", edited.compiledAssemblyNames);

        WriteAssembly(library, "public static class Library { public static int Other => 7; }");
        ScriptCompilationResult rejected = m_fixture.Compile();
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, static diagnostic => diagnostic.id == "CS0117");
    }

    [Fact]
    public void ManagedReferencesReloadByContentAndPreserveThePlayerScope()
    {
        string runtimeDirectory = Path.Combine(m_fixture.projectRoot, "Assets", "Runtime");
        string editorDirectory = Path.Combine(m_fixture.projectRoot, "Assets", "Editor");
        Directory.CreateDirectory(runtimeDirectory);
        Directory.CreateDirectory(editorDirectory);
        string runtimeDll = Path.Combine(runtimeDirectory, "Fixture.RuntimeDependency.dll");
        string editorDll = Path.Combine(editorDirectory, "Fixture.EditorDependency.dll");
        WriteAssembly(runtimeDll, "public static class RuntimeDependency { public static int Value => 7; }");
        WriteAssembly(editorDll, "public static class EditorDependency { public static int Value => 13; }");
        WriteDefinition(runtimeDirectory, "RuntimeScripts", ScriptAssemblyScope.Runtime, Path.GetFileName(runtimeDll));
        WriteDefinition(editorDirectory, "EditorScripts", ScriptAssemblyScope.Editor, Path.GetFileName(editorDll));
        m_fixture.Write("Runtime/ManagedBehavior.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class ManagedBehavior : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = RuntimeDependency.Value;
            }
            """);
        m_fixture.Write("Editor/ManagedView.editor.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class ManagedView : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = EditorDependency.Value;
            }
            """);

        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "ManagedBehavior", 7);
        AssertActiveVersion(reload, m_fixture, "ManagedView", 13);

        WriteAssembly(runtimeDll, "public static class RuntimeDependency { public static int Value => 8; }");
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.NotEqual(first.outputDirectory, replacement.outputDirectory);
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        AssertActiveVersion(reload, m_fixture, "ManagedBehavior", 8);

        ScriptCompilationResult player = m_fixture.CompileRuntimeDeployment();
        Assert.True(player.success, FormatDiagnostics(player));
        Assert.Contains(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == Path.GetFileName(runtimeDll));
        Assert.DoesNotContain(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == Path.GetFileName(editorDll));

        File.WriteAllBytes(runtimeDll, [1, 2, 3]);
        ScriptCompilationResult failed = m_fixture.CompilePending(reload);
        Assert.False(failed.success);
        Assert.False(reload.ApplyPendingReload());
        AssertActiveVersion(reload, m_fixture, "ManagedBehavior", 8);
    }

    [Fact]
    public void InstalledPluginReloadsDeclaredManagedLibraryAndDeploysTransitiveRuntimePackages()
    {
        const string LIBRARY_NAME = "Fixture.PluginEditorLibrary.dll";
        const string RUNTIME_DEFINITION = "Assets/Runtime/Runtime.iasmdef";
        const string EDITOR_DEFINITION = "Assets/Editor/Editor.iasmdef";
        const string EDITOR_LIBRARY = "Assets/Editor/" + LIBRARY_NAME;
        const string RUNTIME_SCRIPT = "Assets/Runtime/PluginPackageBehavior.cs";
        const string EDITOR_SCRIPT = "Assets/Editor/PluginManagedView.editor.cs";
        const string RUNTIME_SOURCE = """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class PluginPackageBehavior : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = Root.Value;
            }
            """;
        const string EDITOR_SOURCE = """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class PluginManagedView : GameBehavior
            {
                [SerializableProperty]
                public int version { get; set; } = EditorLibrary.Value;
            }
            """;
        string feed = Path.Combine(m_fixture.projectRoot, "Packages");
        Directory.CreateDirectory(feed);
        string leaf = CreatePackage(feed, "Fixture.PluginLeaf", "1.0.0", "public static class Leaf { public static int Value => 7; }");
        _ = CreatePackage(
            feed,
            "Fixture.PluginRoot",
            "1.0.0",
            "public static class Root { public static int Value => Leaf.Value; }",
            leaf,
            new XElement("dependency", new XAttribute("id", "Fixture.PluginLeaf"), new XAttribute("version", "[1.0.0]"))
        );
        string library = Path.Combine(m_fixture.projectRoot, LIBRARY_NAME);
        Guid runtimeSourceID = Guid.NewGuid();
        Guid editorSourceID = Guid.NewGuid();
        Guid runtimeDefinitionID = Guid.NewGuid();
        Guid editorDefinitionID = Guid.NewGuid();
        Guid runtimeDirectoryID = Guid.NewGuid();
        Guid editorDirectoryID = Guid.NewGuid();
        byte[] runtimeDefinitionBytes = m_fixture.assets.CreateSourceStore().Encode(
            new ScriptAssemblyDefinitionAsset(
                "Fixture.PluginRuntime",
                ScriptAssemblyScope.Runtime,
                packageReferences: ["Fixture.PluginRoot@1.0.0"]
            )
        );
        byte[] editorDefinitionBytes = m_fixture.assets.CreateSourceStore().Encode(
            new ScriptAssemblyDefinitionAsset("Fixture.PluginEditor", ScriptAssemblyScope.Editor, managedReferences: [LIBRARY_NAME])
        );
        static byte[] AssetMeta(
            SerializationRegistry serialization,
            Guid id,
            AssetSourceKind kind,
            string importer = ""
        ) => serialization.Serialize(
            new ScriptingAssetSourceMeta
            {
                persistentId = id,
                sourceKind = (int)kind,
                importerId = importer
            }
        );
        int revision = 13;
        void Install(
            string root,
            SerializationRegistry serialization
        ) {
            const string DEFINITION_IMPORTER = "inno.editor.script-assembly-definition";
            WriteAssembly(library, $"public static class EditorLibrary {{ public static int Value => {revision}; }}");
            WritePluginPackage(
                root,
                "managed.iplugin",
                serialization,
                new PluginManifest
                {
                    pluginId = "tests.managed",
                    displayName = "Managed plugin",
                    assemblyDefinitions = [RUNTIME_DEFINITION, EDITOR_DEFINITION],
                    managedDependencies = [EDITOR_LIBRARY]
                },
                new Dictionary<string, byte[]>
                {
                    ["Assets/Runtime.imeta"] = AssetMeta(serialization, runtimeDirectoryID, AssetSourceKind.Directory),
                    ["Assets/Editor.imeta"] = AssetMeta(serialization, editorDirectoryID, AssetSourceKind.Directory),
                    [RUNTIME_DEFINITION] = runtimeDefinitionBytes,
                    [RUNTIME_DEFINITION + ".imeta"] = AssetMeta(
                        serialization,
                        runtimeDefinitionID,
                        AssetSourceKind.File,
                        DEFINITION_IMPORTER
                    ),
                    [EDITOR_DEFINITION] = editorDefinitionBytes,
                    [EDITOR_DEFINITION + ".imeta"] = AssetMeta(
                        serialization,
                        editorDefinitionID,
                        AssetSourceKind.File,
                        DEFINITION_IMPORTER
                    ),
                    [EDITOR_LIBRARY] = File.ReadAllBytes(library),
                    [RUNTIME_SCRIPT] = Encoding.UTF8.GetBytes(RUNTIME_SOURCE),
                    [RUNTIME_SCRIPT + ".imeta"] = CreateScriptSourceMeta(serialization, runtimeSourceID),
                    [EDITOR_SCRIPT] = Encoding.UTF8.GetBytes(EDITOR_SOURCE),
                    [EDITOR_SCRIPT + ".imeta"] = CreateScriptSourceMeta(serialization, editorSourceID)
                }
            );
        }
        using var fixture = new ScriptingFixture(Install);
        ConfigurePackageFeed(fixture.projectRoot, feed);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();

        ScriptCompilationResult first = fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        AssertActiveVersion(reload, fixture, "PluginPackageBehavior", 7);
        using Process previous = Process.GetProcessById(Assert.IsType<int>(reload.authoring.processID));
        AssertActiveVersion(reload, fixture, "PluginManagedView", 13);

        revision = 14;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult replacement = fixture.CompilePendingPluginReload(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);

        Assert.True(previous.HasExited);
        Assert.NotEqual(previous.Id, reload.authoring.processID);
        AssertActiveVersion(reload, fixture, "PluginPackageBehavior", 7);
        AssertActiveVersion(reload, fixture, "PluginManagedView", 14);
        ScriptCompilationResult player = fixture.CompileRuntimeDeployment();
        Assert.True(player.success, FormatDiagnostics(player));
        Assert.Contains(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == "Fixture.PluginRoot.dll");
        Assert.Contains(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == "Fixture.PluginLeaf.dll");
        Assert.DoesNotContain(player.runtimeAssemblyPaths, path => Path.GetFileName(path) == LIBRARY_NAME);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("contract")]
    public void RejectsGeneratorInputsBeforeSourceCompilationAndPreservesPublishedArtifacts(string failure)
    {
        m_fixture.Write("Value.cs", "public sealed class Value { public int number => 7; }");
        string directory = m_fixture.CreateDeploymentRuntime();
        ScriptCompilationResult first = m_fixture.CompileRuntimeDeployment(directory);
        Assert.True(first.success, FormatDiagnostics(first));
        Dictionary<string, byte[]> artifacts = first.runtimeAssemblyPaths.ToDictionary(
            static path => path,
            static path => SHA256.HashData(File.ReadAllBytes(path))
        );
        string generatorPath = Path.Combine(directory, "Inno.Runtime.Generators.dll");
        switch (failure)
        {
            case "missing":
                File.Delete(generatorPath);
                break;
            case "corrupt":
                File.WriteAllBytes(generatorPath, [1, 2, 3]);
                break;
            case "contract":
                WriteAssembly(generatorPath, """
                    [assembly: System.Reflection.AssemblyMetadata("Inno.ScriptingGeneratorContract", "different-inputs")]
                    public sealed class DifferentGenerator {}
                    """);
                break;
        }
        var progress = new Stages();
        ScriptCompilationResult rejected = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, static value => value.id == "INNO2012" && value.message.Contains("Inno.Runtime.Generators"));
        Assert.DoesNotContain(progress.values, static value => value.Contains("script type identities", StringComparison.Ordinal));
        Assert.Empty(rejected.compiledAssemblyNames);
        foreach ((string path, byte[] hash) in artifacts)
        {
            Assert.Equal(hash, SHA256.HashData(File.ReadAllBytes(path)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsMissingOrChangedRuntimeApiBeforeCompilingAnUnrelatedScript(bool changedMember)
    {
        m_fixture.Write("Value.cs", "public sealed class Value {}");
        string directory = m_fixture.CreateDeploymentRuntime();
        string graphPath = Path.Combine(directory, "Inno.Core.Collections.dll");
        if (changedMember)
        {
            WriteAssembly(graphPath, "namespace Inno.Core.Collections; public sealed class GraphDocument {}");
        }
        else
        {
            File.Delete(graphPath);
        }
        var progress = new Stages();
        ScriptCompilationResult rejected = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, value => (
            value.id == "INNO2013"
            && value.filePath == "Inno.Core.Collections.dll"
            && (!changedMember || value.message.Contains("Clone", StringComparison.Ordinal))
        ));
        Assert.DoesNotContain(progress.values, static value => value.Contains("script type identities", StringComparison.Ordinal));
    }

    [Fact]
    public void CompilationUsesTheValidatedReferenceBytesAfterInputFilesChange()
    {
        m_fixture.Write("GraphValue.cs", """
            using InnoEngine.Graphs;
            public sealed class GraphValue
            {
                public GraphDocument Copy(GraphDocument source) => source.Clone();
            }
            """);
        string directory = m_fixture.CreateDeploymentRuntime();
        string graphPath = Path.Combine(directory, "Inno.Core.Collections.dll");
        var progress = new Stages
        {
            onStage = stage =>
            {
                if (stage == "Target Player runtime references resolved.")
                {
                    File.Delete(graphPath);
                }
            }
        };
        ScriptCompilationResult result = m_fixture.CompileRuntimeDeployment(directory, progress);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.False(File.Exists(graphPath));
        Assert.NotEmpty(result.compiledAssemblyNames);
    }

    private void WriteAssembly(
        string path,
        string source,
        string? dependency = null
    ) {
        IEnumerable<MetadataReference> framework = m_fixture.compilationEnvironment.Capture().frameworkReferences
            .Select(static reference => MetadataReference.CreateFromFile(reference));
        CSharpCompilation compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(path),
            [CSharpSyntaxTree.ParseText(source)],
            dependency is null ? framework : framework.Append(MetadataReference.CreateFromFile(dependency)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using FileStream output = File.Create(path);
        Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(output);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    private string CreatePackage(
        string feed,
        string id,
        string version,
        string source,
        string? compileDependency = null,
        XElement? packageDependency = null
    ) {
        string output = Path.Combine(feed, version);
        Directory.CreateDirectory(output);
        string library = Path.Combine(output, id + ".dll");
        WriteAssembly(library, source, compileDependency);
        using ZipArchive package = ZipFile.Open(Path.Combine(feed, $"{id}.{version}.nupkg"), ZipArchiveMode.Create);
        _ = package.CreateEntryFromFile(library, $"lib/net10.0/{id}.dll");
        using Stream manifest = package.CreateEntry(id + ".nuspec").Open();
        new XDocument(
            new XElement(
                "package",
                new XElement(
                    "metadata",
                    new XElement("id", id),
                    new XElement("version", version),
                    new XElement("authors", "InnoEngine tests"),
                    new XElement("description", "Managed scripting test package."),
                    new XElement("dependencies", new XElement("group", new XAttribute("targetFramework", "net10.0"), packageDependency))
                )
            )
        ).Save(manifest);
        return library;
    }

    private void WritePackageDefinition(
        string directory,
        string name,
        ScriptAssemblyScope scope,
        params string[] packages
    ) => File.WriteAllBytes(
        Path.Combine(directory, name + ".iasmdef"),
        m_fixture.assets.CreateSourceStore().Encode(
            new ScriptAssemblyDefinitionAsset(name, scope, packageReferences: packages)
        )
    );

    private void WriteDefinition(
        string directory,
        string name,
        ScriptAssemblyScope scope,
        string dll
    ) => File.WriteAllBytes(
        Path.Combine(directory, name + ".iasmdef"),
        m_fixture.assets.CreateSourceStore().Encode(
            new ScriptAssemblyDefinitionAsset(name, scope, managedReferences: [dll])
        )
    );

    private static void ConfigurePackageFeed(
        string projectRoot,
        string feed,
        string packageCache = "./PackageCache"
    ) => new XDocument(
        new XElement(
            "configuration",
            new XElement(
                "packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "test"), new XAttribute("value", feed))
            ),
            new XElement(
                "config",
                new XElement(
                    "add",
                    new XAttribute("key", "globalPackagesFolder"),
                    new XAttribute("value", packageCache)
                )
            )
        )
    ).Save(Path.Combine(projectRoot, "NuGet.Config"));

    private sealed class ObservedPackageEnvironment(
        IScriptCompilationEnvironmentProvider inner,
        Action onPackageSelection
    ) : IScriptCompilationEnvironmentProvider
    {
        public ScriptCompilationInputs Capture(CancellationToken cancellationToken = default) => inner.Capture(cancellationToken);

        public async ValueTask<ScriptPackageAssets> RestorePackagesAsync(
            IReadOnlyList<ScriptPackageReference> references,
            string runtimeIdentifier,
            bool refresh = false,
            CancellationToken cancellationToken = default
        ) {
            ScriptPackageAssets selected = await inner.RestorePackagesAsync(references, runtimeIdentifier, refresh, cancellationToken);
            onPackageSelection();
            return selected;
        }
    }

    private sealed class Stages : IProgress<ScriptCompilationProgress>
    {
        public void Report(ScriptCompilationProgress value)
        {
            values.Add(value.stage);
            onStage?.Invoke(value.stage);
        }

        internal List<string> values { get; } = [];
        internal Action<string>? onStage { get; init; }
    }
}
