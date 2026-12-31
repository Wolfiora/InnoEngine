using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.IO;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.Shaders;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Plugins;
using Inno.Rendering;
using Inno.Rendering.Shaders;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.Testing.Scripting;

namespace Inno.Editor.Scripting.Tests;

public sealed class ScriptCompilationTests : ScriptingPipelineFixture
{
    [Fact]
    public void ImplementationEditsReuseConsumersButConstantsAndDefaultArgumentsInvalidateThem()
    {
        Define("Foundation", []);
        Define("Combat", ["Foundation"]);
        m_fixture.Write("Combat/Caller.cs", "public static class Caller { public static int Read() => Rules.Value() + Rules.Bonus; }");
        ScriptCompilationResult baseline = CompileRules(1, 3, 5);
        ScriptCompilationResult edited = CompileRules(2, 3, 5);
        Assert.NotEqual(baseline.outputDirectory, edited.outputDirectory);
        Assert.Contains("Foundation", edited.compiledAssemblyNames);
        Assert.Contains("Combat", edited.reusedAssemblyNames);
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(baseline.outputDirectory!, "Combat.dll")),
            File.ReadAllBytes(Path.Combine(edited.outputDirectory!, "Combat.dll"))
        );
        ScriptCompilationResult constant = CompileRules(2, 4, 5);
        Assert.Contains("Combat", constant.compiledAssemblyNames);
        ScriptCompilationResult argument = CompileRules(2, 4, 6);
        Assert.Contains("Combat", argument.compiledAssemblyNames);
        m_fixture.Write("Foundation/Shared.cs", """
            public static class Shared { public static int Read() => 7; }
            """);
        m_fixture.Write("Combat/Consumer.cs", "public static class Consumer { public static int Read() => Shared.Read(); }");
        ScriptCompilationResult granted = m_fixture.Compile();
        Assert.True(granted.success, FormatDiagnostics(granted));
        m_fixture.Write("Foundation/Shared.cs", """
            [System.Obsolete("Retire this dependency", true)]
            public static class Shared { public static int Read() => 7; }
            """);
        ScriptCompilationResult obsolete = m_fixture.Compile();
        Assert.Contains(obsolete.diagnostics, static diagnostic => diagnostic.id == "CS0619");
        m_fixture.Write("Foundation/Shared.cs", "internal static class Shared { internal static int Read() => 7; }");
        ScriptCompilationResult revoked = m_fixture.Compile();
        Assert.Contains(revoked.diagnostics, static diagnostic => diagnostic.id == "CS0122");

        ScriptCompilationResult annotated = CompileAnnotated("Combat", "short", 5, "int");
        Assert.True(annotated.success, FormatDiagnostics(annotated));
        ScriptCompilationResult body = CompileAnnotated("Combat", "a different implementation", 55_555, "int");
        Assert.True(body.success, FormatDiagnostics(body));
        Assert.Contains("Foundation", body.compiledAssemblyNames);
        Assert.Contains("Combat", body.reusedAssemblyNames);

        ScriptCompilationResult attribute = CompileAnnotated("Other", "a different implementation", 55_555, "int");
        Assert.True(attribute.success, FormatDiagnostics(attribute));
        Assert.Contains("Combat", attribute.compiledAssemblyNames);
        ScriptCompilationResult signature = CompileAnnotated("Other", "a different implementation", 55_555, "long");
        Assert.True(signature.success, FormatDiagnostics(signature));
        Assert.Contains("Combat", signature.compiledAssemblyNames);

        ScriptCompilationResult CompileAnnotated(
            string consumer,
            string text,
            int value,
            string returnType
        ) {
            m_fixture.Write("Foundation/Shared.cs", $$"""
                [assembly: System.Reflection.AssemblyMetadata("Consumer", "{{consumer}}")]
                public static class Shared
                {
                    internal static string Describe() => "{{text}}";
                    public static int Read() => {{value}};
                    internal static {{returnType}} Next() => Read() + 1;
                }
                """);
            return m_fixture.Compile();
        }

        void Define(
            string name,
            string[] references
        ) {
            string root = Directory.CreateDirectory(Path.Combine(m_fixture.projectRoot, "Assets", name)).FullName;
            File.WriteAllBytes(
                Path.Combine(root, name + ".iasmdef"),
                m_fixture.assets.CreateSourceStore().Encode(
                    new ScriptAssemblyDefinitionAsset(name, ScriptAssemblyScope.Runtime, references)
                )
            );
        }

        ScriptCompilationResult CompileRules(
            int implementation,
            int bonus,
            int defaultValue
        ) {
            m_fixture.Write("Foundation/Rules.cs", $$"""
                public static class Rules
                {
                    public const int Bonus = {{bonus}};
                    public static int Value(int x = {{defaultValue}}) => x + {{implementation}};
                }
                """);
            ScriptCompilationResult result = m_fixture.Compile();
            Assert.True(result.success, FormatDiagnostics(result));
            return result;
        }
    }

    [Theory]
    [InlineData("ExplicitRuntime.tests.cs")]
    [InlineData("ExplicitRuntime.editor.cs")]
    public void RuntimeDeploymentExcludesScopedScriptsInsideExplicitRuntimeDefinitions(string filename)
    {
        string definitionPath = Path.Combine(m_fixture.projectRoot, "Assets", "Runtime", "Runtime.iasmdef");
        Directory.CreateDirectory(Path.GetDirectoryName(definitionPath)!);
        File.WriteAllBytes(
            definitionPath,
            m_fixture.assets.CreateSourceStore().Encode(
                new ScriptAssemblyDefinitionAsset("RuntimeScripts", ScriptAssemblyScope.Runtime)
            )
        );
        m_fixture.Write("Runtime/" + filename, """
            #error Runtime deployment must not compile project tests.
            public static class ExplicitRuntimeTestSentinel {}
            """);

        ScriptCompilationResult result = m_fixture.CompileRuntimeDeployment();

        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameworkTypesBindOnlyToTheSelectedSdkReferences(bool runtimeDeployment)
    {
        m_fixture.Write("FrameworkContract.cs", """
            using System;
            using System.Xml;

            public sealed class FrameworkContract
            {
                public string Read(string address, string text)
                {
                    var uri = new Uri(address);
                    var document = new XmlDocument();
                    document.LoadXml(text);
                    return uri.Host + document.DocumentElement!.Name;
                }
            }
            """);
        ScriptCompilationResult result = runtimeDeployment ? m_fixture.CompileRuntimeDeployment() : m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PluginContractsCompileFromTheInstalledPackage(bool runtimeDeployment)
    {
        string source = "using InnoEditor.Annotations;\n"
                        + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "PluginContracts", "Controller.cs.txt")) + """

            [Icon(IconIDs.FILE)]
            public sealed class PluginAnnotatedAsset : AssetObject
            {
                [Header("Custom asset")]
                public int value { get; set; }
            }
            """;
        Guid controllerID = Guid.NewGuid();
        Guid importerID = Guid.NewGuid();
        void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "controller.iplugin",
            serialization,
            new PluginManifest { pluginId = "fixture.controller", displayName = "Controller and Audio" },
            new Dictionary<string, byte[]>
            {
                ["Assets/Controller.cs"] = Encoding.UTF8.GetBytes(source),
                ["Assets/Controller.cs.imeta"] = CreateScriptSourceMeta(serialization, controllerID),
                ["Assets/Tone.editor.cs"] = File.ReadAllBytes(
                    Path.Combine(AppContext.BaseDirectory, "PluginContracts", "Tone.editor.cs.txt")
                ),
                ["Assets/Tone.editor.cs.imeta"] = CreateScriptSourceMeta(serialization, importerID)
            }
        );
        using var fixture = new ScriptingFixture(Install);
        if (runtimeDeployment)
        {
            ScriptCompilationResult deployment = fixture.CompileRuntimeDeployment();
            Assert.True(deployment.success, FormatDiagnostics(deployment));
            string pluginAssembly = Assert.Single(
                deployment.runtimeAssemblyPaths,
                static path => Path.GetFileName(path).StartsWith("Inno.Plugin.", StringComparison.Ordinal)
            );
            Assert.False(ContainsCustomAttribute(pluginAssembly, nameof(HeaderAttribute)));
            Assert.False(ContainsCustomAttribute(pluginAssembly, nameof(IconAttribute)));
            return;
        }
        fixture.Write("InputConsumer.cs", """
            using InnoEngine.Input;
            using InnoEngine.Runtime;
            [RuntimeModule("fixture.consumer", dependencies = ["fixture.controller"])]
            public sealed class Consumer : RuntimeModule
            {
                private InputDeviceConnection? m_device;
                protected override void OnUpdate(RuntimeContext context) => m_device ??= Input.ConnectDevice("fixture.consumer");
                protected override void OnStop(RuntimeContext context) => m_device?.Dispose();
            }
            """);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        Assert.Equal(
            Guid.Parse("c64bbcb2-f7ee-48f2-85df-4506dc7b86d5"),
            Assert.Single(reload.authoring.manifest!.importers, static importer => importer.id == "fixture.unsigned-pcm").assetTypeID
        );
        using var execution = new PluginExecutionFixture(fixture);
        execution.Publish(result);
        Assert.Equal(0.5, execution.ReadControl());
        source = source.Replace("SetValue(\"left\", 0.5)", "SetValue(\"left\", 0.75)", StringComparison.Ordinal);
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult updated = fixture.CompilePendingPluginReload(reload);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        execution.Publish(updated);
        Assert.Equal(0.75, execution.ReadControl());

        string workingSource = source;
        source = workingSource.Replace("fixture.controller\"", "inno.runtime.input\"", StringComparison.Ordinal)
            .Replace(", dependencies = [\"inno.runtime.input\"]", string.Empty, StringComparison.Ordinal);
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult conflict = fixture.CompilePendingPluginReload(reload);
        Assert.True(conflict.success, FormatDiagnostics(conflict));
        execution.Reject(conflict, "Runtime module ID 'inno.runtime.input' is duplicated");
        fixture.RejectPluginCandidate();
        CompleteUnloadVerification(reload);
        Assert.Equal(0.75, execution.ReadControl());
        source = workingSource;
        source = source.Replace("dependencies = [", "requiresRestart = true, dependencies = [", StringComparison.Ordinal);
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult exclusive = fixture.CompilePendingPluginReload(reload);
        Assert.True(exclusive.success, FormatDiagnostics(exclusive));
        execution.Reject(exclusive, "requires a host restart");
        fixture.RejectPluginCandidate();
        CompleteUnloadVerification(reload);
        Assert.Same(updated, reload.activeCompilation);
        Assert.Equal(0.75, execution.ReadControl());

        source = workingSource.Replace(
            "=> Console.WriteLine(\"Controller fixture activated.\")",
            "=> throw new InvalidOperationException(\"bad candidate\")",
            StringComparison.Ordinal
        );
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult bad = fixture.CompilePendingPluginReload(reload);
        Assert.True(bad.success, FormatDiagnostics(bad));
        execution.Reject(bad, "bad candidate");
        fixture.RejectPluginCandidate();
        CompleteUnloadVerification(reload);
        Assert.Same(updated, reload.activeCompilation);
        Assert.Equal(0.75, execution.ReadControl());
        File.Delete(Path.Combine(fixture.projectRoot, "Assets", "InputConsumer.cs"));
        fixture.assets.Rescan();
        File.Delete(Path.Combine(fixture.projectRoot, "Plugins", "controller.iplugin"));
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult removed = fixture.CompilePendingPluginReload(reload);
        Assert.True(removed.success, FormatDiagnostics(removed));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        execution.Publish(removed, "removed");
        Assert.Empty(fixture.activePlugins);
        Assert.Empty(reload.authoring.manifest!.importers);
        reload.Dispose();
        CompleteUnloadVerification(reload);
    }

    [Fact]
    public void InstalledScenePluginBindsCommittedMembersThroughTheProjectedSdk()
    {
        const string COMPONENT_SOURCE = """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class FixtureSceneComponent : GameBehavior
            {
                [SerializableProperty]
                public int value { get; set; }
            }
            """;
        const string SYSTEM_SOURCE = """
            using InnoEngine.Scene;

            public sealed class FixtureSceneSystem : GameSystem
            {
                protected override void OnUpdate()
                {
                    foreach (FixtureSceneComponent component in GetComponents<FixtureSceneComponent>())
                    {
                        if (component.identity.runtimeIdentity is { } live &&
                            ReferenceEquals(component, World.FindCommitted<FixtureSceneComponent>(live)) &&
                            ReferenceEquals(component.gameObject,
                                World.FindCommitted<GameObject>(component.gameObject.identity.persistentID)))
                        {
                            component.value++;
                        }
                    }
                }
            }
            """;
        const string EDITOR_SOURCE = """
            using InnoEditor.Scene;

            public sealed class FixtureScenePlacement
            {
                public SceneEditBatch CreateChild(SceneObjectSnapshot parent)
                {
                    var batch = new SceneEditBatch(parent);
                    SceneObjectDraft child = batch.CreateGameObject();
                    child.name = "Child";
                    child.tag = "Lamp";
                    child.layer = new InnoEngine.Scene.GameLayer(3);
                    return batch;
                }

                public SceneObjectMove PlaceUnder(SceneObjectSnapshot child, SceneObjectSnapshot parent)
                {
                    return new SceneObjectMove
                    {
                        placement = ScenePlacement.Inside,
                        expectedHierarchyRevision = parent.hierarchyRevision,
                        expectedSources = new[] { new SceneMoveSource
                        {
                            sceneID = child.scene.persistentID,
                            hierarchyRevision = child.hierarchyRevision
                        } }
                    };
                }
            }
            """;
        using var fixture = new ScriptingFixture(Install);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        using var execution = new PluginExecutionFixture(fixture);
        execution.Publish(compiled, "scene");

        static void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "scene-contract.iplugin",
            serialization,
            new PluginManifest { pluginId = "fixture.scene-contract", displayName = "Scene contract" },
            new Dictionary<string, byte[]>
            {
                ["Assets/FixtureSceneComponent.cs"] = Encoding.UTF8.GetBytes(COMPONENT_SOURCE),
                ["Assets/FixtureSceneComponent.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid()),
                ["Assets/FixtureSceneSystem.cs"] = Encoding.UTF8.GetBytes(SYSTEM_SOURCE),
                ["Assets/FixtureSceneSystem.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid()),
                ["Assets/SceneContract.editor.cs"] = Encoding.UTF8.GetBytes(EDITOR_SOURCE),
                ["Assets/SceneContract.editor.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
            }
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceLocalAssetPathsUseCompileTimeOwnershipAcrossDeployments(bool runtimeDeployment)
    {
        m_fixture.Write("Nested,=Folder/SourceLocalPathProbe.cs", """
            using InnoEngine.Assets;
            public static class SourceLocalPathProbe
            {
                public static AssetPath Resolve() => AssetPath.Source("Materials/Default.imaterial");
                public static AssetPath Sibling() => AssetPath.Relative("Reward.txt");
            }
            """);
        ScriptCompilationResult result = runtimeDeployment ? m_fixture.CompileRuntimeDeployment() : m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        string assemblyPath = Path.Combine(result.outputDirectory!, "Inno.GameScripts.dll");
        Assert.Equal(AssetPath.Project("Materials/Default.imaterial"), InvokePublicPathProbe(assemblyPath));
        Assert.Equal(AssetPath.Project("Nested,=Folder/Reward.txt"), InvokePublicPathProbe(assemblyPath, "Sibling"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceLocalAssetPathsFollowInstalledPluginOwnership(bool runtimeDeployment)
    {
        using var fixture = new ScriptingFixture((
            root,
            serialization
        ) => WritePluginPackage(
            root,
            "local-path.iplugin",
            serialization,
            new PluginManifest
            {
                pluginId = "tests.local-path",
                displayName = "Source Ownership Fixture"
            },
            new Dictionary<string, byte[]>
            {
                ["Assets/Nested.imeta"] = serialization.Serialize(
                    new ScriptingAssetSourceMeta { persistentId = Guid.NewGuid(), sourceKind = (int)AssetSourceKind.Directory }
                ),
                ["Assets/Nested/SourceLocalPathProbe.cs"] = Encoding.UTF8.GetBytes("""
                    using InnoEngine.Assets;
                    public static class SourceLocalPathProbe
                    {
                        public static AssetPath Resolve() => AssetPath.Source("Materials/Default.imaterial");
                        public static AssetPath Sibling() => AssetPath.Relative("Reward.txt");
                    }
                    """),
                ["Assets/Nested/SourceLocalPathProbe.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
            }
        ));
        ScriptCompilationResult result = runtimeDeployment ? fixture.CompileRuntimeDeployment() : fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        string assemblyPath = Assert.Single(
            result.runtimeAssemblyPaths.Where(static path => Path.GetFileName(path).StartsWith("Inno.Plugin.", StringComparison.Ordinal))
        );
        AssetPath path = InvokePublicPathProbe(assemblyPath);
        Assert.Equal(new AssetSourceID("tests.local-path"), path.source);
        Assert.Equal("Materials/Default.imaterial", path.localPath);
        Assert.Equal(new AssetPath(path.source, "Nested/Reward.txt"), InvokePublicPathProbe(assemblyPath, "Sibling"));
    }

    [Fact]
    public void SourceLocalAssetPathsPreserveCallerSemanticsInIdeReferencesAndProjectMapping()
    {
        m_fixture.Write("Nested,=Folder/SourceLocalPathProbe.cs", """
            using InnoEngine.Assets;
            public static class SourceLocalPathProbe
            {
                public static AssetPath Resolve() => AssetPath.Source("Materials/Default.imaterial");
            }
            """);
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        XDocument project = XDocument.Load(Path.Combine(m_fixture.projectRoot, "Inno.GameScripts.csproj"));
        string map = Assert.Single(project.Descendants("PathMap")).Value;
        Assert.Contains("Nested,,==Folder", map, StringComparison.Ordinal);
        Assert.Contains("project::./Nested,,==Folder", map, StringComparison.Ordinal);
        Assert.Contains(
            project.Descendants("HintPath"),
            reference => ContainsCustomAttribute(Path.GetFullPath(reference.Value, m_fixture.projectRoot), "CallerFilePathAttribute")
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeneratedRegistrationUsesTargetFrameworkReferenceContracts(bool runtimeDeployment)
    {
        m_fixture.Write("FrameworkReferenceProbe.cs", """
            using InnoEngine.Mathematics;
            using InnoEngine.Scene;
            public sealed class FrameworkReferenceProbe : GameBehavior
            {
                public Vector2 point { get; set; }
            }
            """);
        ScriptCompilationResult result = runtimeDeployment ? m_fixture.CompileRuntimeDeployment() : m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        using FileStream stream = File.OpenRead(Path.Combine(result.outputDirectory!, "Inno.GameScripts.dll"));
        using var executable = new PEReader(stream);
        MetadataReader metadata = executable.GetMetadataReader();
        Assert.DoesNotContain(
            metadata.AssemblyReferences,
            handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name) == "System.Private.CoreLib"
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RegistrationImplementationReferencesDoNotExposeIgnoredApi(bool runtimeDeployment)
    {
        m_fixture.Write("IgnoredApiProbe.cs", """
            using InnoEngine.Scene;
            public static class IgnoredApiProbe
            {
                public static void Capture(SceneAsset value) => value.CaptureFrom(null!, null!, null!);
            }
            """);
        ScriptCompilationResult result = runtimeDeployment ? m_fixture.CompileRuntimeDeployment() : m_fixture.Compile();
        Assert.False(result.success);
        Assert.Contains(
            result.diagnostics,
            static diagnostic => diagnostic.id == "CS1061" && diagnostic.message.Contains("CaptureFrom", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void DispatchObservationIsAvailableInRuntimeCompilationAndIdeReferences()
    {
        m_fixture.Write("DispatchObservation.cs", """
            using System;
            using InnoEngine.Events;
            public static class DispatchObservationProbe
            {
                public static void Attach(
                    EventDispatcher dispatcher,
                    Action<Event> observer
                ) {
                    dispatcher.dispatched += observer;
                }
                public static void Detach(
                    EventDispatcher dispatcher,
                    Action<Event> observer
                ) {
                    dispatcher.dispatched -= observer;
                }
            }
            """);
        ScriptCompilationResult compilation = m_fixture.CompileRuntimeDeployment();
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        m_fixture.compiler.GenerateProjectFiles();
        foreach (string project in new[]
        {
            "Inno.GameScripts.csproj",
            "Inno.EditorScripts.csproj"
        }

        ) {
            XDocument document = XDocument.Load(Path.Combine(m_fixture.projectRoot, project));
            bool found = false;
            foreach (XElement reference in document.Descendants("HintPath"))
            {
                using FileStream stream = File.OpenRead(Path.GetFullPath(reference.Value, m_fixture.projectRoot));
                using var executable = new PEReader(stream);
                MetadataReader metadata = executable.GetMetadataReader();
                foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
                {
                    TypeDefinition type = metadata.GetTypeDefinition(handle);
                    if (metadata.GetString(type.Namespace) != "InnoEngine.Events" || metadata.GetString(type.Name) != "EventDispatcher")
                    {
                        continue;
                    }
                    found = type
                        .GetEvents()
                        .Any(eventHandle => metadata.GetString(metadata.GetEventDefinition(eventHandle).Name) == "dispatched");
                }
            }

            Assert.True(found, $"The IDE reference set in {project} must contain the dispatch observation event.");
        }
    }

    [Fact]
    public void ShaderPreviewOptionalInputsRemainNullableInTheLogicalAndImplementationApis()
    {
        m_fixture.Write("NullablePreview.editor.cs", """
            #nullable enable
            #pragma warning error CS8625, CS8602, CS8604
            using InnoEngine.Rendering;
            using InnoEditor.Shaders;
            public sealed class NullablePreviewProbe
            {
                public bool Resolve(ShaderPreviewContext preview, IRenderResourceService resources)
                    => resources.TryResolveMaterialArtifact(preview.resourceID, preview.artifact, preview.material,
                        new ShaderContractID("test.surface"), new ShaderPassRoleID("test.color"),
                        ShaderProgramKind.Raster, null, null, preview.diagnostics, out _);
                public void TypedCallback(RenderGraphBuilder graph)
                    => graph.AddRasterPass("typed", new RenderPhaseID("test"), "payload",
                        static (value, context) => Consume(value));
                private static void Consume(string value) { _ = value.Length; }
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Fact]
    public void ShaderDraftQueryEditsUndoAndReopenThroughTheActionCatalog()
    {
        SerializationRegistry serialization = m_fixture.host.serialization;
        var references = new AssetSerializationContext();
        SerializationContext context = references.Create(m_fixture.assets);
        AssetPath path = AssetPath.Project("Presentation.ishader");
        var templates = new ShaderGraphTemplates();
        var codec = new GraphDocumentCodec();
        File.WriteAllBytes(
            Path.Combine(m_fixture.projectRoot, "Assets", path.localPath),
            codec.Encode(templates.CreateRaster(serialization, context), serialization)
        );
        Assert.True(m_fixture.assets.Import(path));
        Assert.True(m_fixture.assets.TryGetPersistentID(path, out Guid assetID));
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        using IDisposable scope = m_fixture.editorSession.EnterExecutionScope();
        IEditorInteractionHost actions = runtime.interactions;
        EditorQueryDescriptor descriptor = Assert.Single(actions.DescribeQueries("shader/draft"));
        var query = new EditorQueryRequest(
            descriptor.query,
            argumentJson: $"\"{assetID}\"",
            expectedGeneration: descriptor.generation
        );
        var retired = new EditorQueryRequest(descriptor.query, argumentJson: query.argumentJson, expectedGeneration: Guid.NewGuid());
        Assert.Equal(EditorActionStatus.Conflict, actions.CaptureQuery(retired).status);
        Assert.Equal(EditorActionStatus.Unavailable, actions.CaptureQuery(query).status);
        Open();
        ShaderDraftSnapshot draft = Read();
        Assert.NotEmpty(draft.ports);
        JsonElement payload = JsonSerializer.SerializeToElement(draft);
        Assert.Equal(draft.assignment.revision, payload.GetProperty("assignment").GetProperty("revision").GetGuid());
        Assert.Equal(draft.ports.Count, payload.GetProperty("ports").EnumerateObject().Count());
        GraphDocument graph = draft.Read(serialization);
        var property = new ShaderPropertyID("gain");
        var presentation = new ShaderParameterPresentation { group = "Surface", hasRange = true, maximum = 2 };
        ShaderParameterPresentation.Write(graph, property, presentation, serialization, context);
        Assert.False(ReadPresentation().hasRange);
        EditorActionRequest edit = actions.CreateRequest(
            ShaderActionIDs.EDIT_DRAFT,
            draft.CreateEdit(graph, "Edit gain", serialization)
        );
        Execute(edit);
        Assert.Equal("Surface", ReadPresentation().group);
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(edit).status);
        Execute(new EditorActionRequest("editor/undo"));
        Assert.False(ReadPresentation().hasRange);
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(edit).status);
        Execute(new EditorActionRequest("editor/redo"));
        Execute(actions.CreateRequest(EditorDocumentActionIDs.SAVE, draft.assignment.documentID));
        Assert.True(actions.documents.Close(draft.assignment.documentID, EditorDocumentCloseMode.Discard));
        Open();
        Assert.NotEqual(draft.assignment.documentID, Read().assignment.documentID);
        Assert.Equal(2, ReadPresentation().maximum);
        Assert.Equal(EditorActionStatus.TargetUnavailable, actions.Execute(edit).status);

        void Open()
        {
            Assert.True(m_fixture.assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
            Execute(new EditorActionRequest(AssetActionIDs.OPEN, [EditorObjectReference.Capture(entry)]));
            runtime.Flush();
        }

        void Execute(EditorActionRequest request)
        {
            EditorActionResult result = actions.Execute(request);
            Assert.True(result.succeeded, result.message);
        }

        ShaderDraftSnapshot Read()
        {
            EditorQueryResult result = actions.CaptureQuery(query);
            Assert.True(result.succeeded, result.message);
            return Assert.IsType<ShaderDraftSnapshot>(result.value);
        }

        ShaderParameterPresentation ReadPresentation()
            => ShaderParameterPresentation.Read(Read().Read(serialization), property, serialization, context);
    }

    [Fact]
    public void ShaderNodeExtensionsCompileThroughTheEditorOnlyLogicalApi()
    {
        m_fixture.Write("ShaderNodeProbe.editor.cs", """
            using System.Collections.Generic;
            using System.Threading;
            using InnoEngine.Graphs;
            using InnoEngine.Serialization;
            using InnoEngine.Assets;
            using InnoEngine.Rendering;
            using InnoEditor.Assets;
            using InnoEditor.Interactions;
            using InnoEditor.Rendering.Shaders;
            using InnoEditor.Rendering.Assets;
            using InnoEditor.Shaders;
            using InnoEditor.Rendering;

            public sealed class PipelineSettingsProbe(SerializationRegistry serialization)
            {
                private readonly NativeAssetSourceSerialization m_sources = new();

                public EditorQueryRequest ReadScene(EditorQueryDescriptor query, EditorObjectReference scene)
                    => new(query.query, [scene], expectedGeneration: query.generation);

                public EditorQueryRequest ReadComponentTypes(EditorQueryDescriptor query)
                    => new(query.query, argumentJson: $"\"{InnoEditor.Scene.SceneObjectKind.Component}\"",
                        expectedGeneration: query.generation);

                public EditorQueryRequest ReadDraft(EditorQueryDescriptor query, System.Guid assetID)
                    => new(query.query, argumentJson: $"\"{assetID}\"", expectedGeneration: query.generation);

                public EditorActionRequest StructuredRequest(
                    EditorActionDescriptor action,
                    ISerializable value,
                    IReadOnlyList<EditorObjectReference> targets
                )
                {
                    byte[] data = serialization.Encode(writer =>
                        writer.WriteObject("argument", child => child.WriteProperties(value)));
                    return new(action.action, action.argumentContract, data, targets, expectedGeneration: action.generation);
                }

                public InnoEditor.Scene.ScenePropertyAssignments ChangeProperty(
                    InnoEditor.Scene.ScenePropertySnapshot property,
                    string json
                ) => new()
                {
                    assignments =
                    [
                        new InnoEditor.Scene.ScenePropertyAssignment
                        {
                            property = property.inspection.name,
                            valueContract = property.contracts[0].contract,
                            json = json
                        }
                    ]
                };

                public EditorActionRequest[] Stage(
                    IReadOnlyDictionary<string, EditorActionDescriptor> catalog,
                    EditorObjectReference target,
                    ShaderNodeCreation creation,
                    ShaderRerouteCreation reroute,
                    ShaderGraphSelection selection,
                    ShaderGraphPaste paste,
                    EditorSelectionRange range,
                    InnoEditor.Settings.EditorSettingsEdit editor,
                    InnoEditor.Settings.ProjectSettingsEdit project,
                    InnoEditor.Exporting.BuildSettingsEdit build
                )
                {
                    build.value.gameProductName = "Probe";
                    build.value.gameTarget = new InnoEditor.Build.BuildTargetID("tests-target");
                    build.value.gameManagedDeployment = new InnoEditor.Build.Managed.ManagedDeploymentID("tests-deployment");
                    return
                    [
                        Stage("editor/select-range", range, [target]),
                        Stage(ShaderActionIDs.CREATE_NODE, creation, [target]),
                        Stage(ShaderActionIDs.REROUTE, reroute, [target]),
                        Stage(ShaderActionIDs.COPY, selection, [target]),
                        Stage(ShaderActionIDs.PASTE, paste, [target]),
                        Stage(InnoEditor.Settings.SettingsActionIDs.APPLY_EDITOR, editor, []),
                        Stage(InnoEditor.Settings.SettingsActionIDs.APPLY_PROJECT, project, []),
                        Stage(InnoEditor.Exporting.BuildSettingsActionIDs.APPLY, build, [])
                    ];

                    EditorActionRequest Stage(string id, ISerializable value, EditorObjectReference[] targets)
                        => StructuredRequest(catalog[id], value, targets);
                }

                public AssetImportSettingsRequest CaptureImporter<T>(
                    AssetSerializationServices services,
                    T settings,
                    string fingerprint
                ) where T : class, ISerializable
                {
                    AssetPropertySnapshot properties = services.CaptureProperties(settings);
                    return new AssetImportSettingsRequest
                    {
                        typeID = properties.stableTypeID,
                        fingerprint = fingerprint,
                        data = properties.data.ToArray()
                    };
                }

                public IReadOnlyList<ShaderNodePort> Ports(ShaderDraftSnapshot draft, GraphNodeRecord node)
                    => draft.ports[node.id.value];

                public EditorActionRequest EditShader(
                    EditorActionDescriptor action,
                    ShaderDraftSnapshot draft,
                    SerializationContext context
                )
                {
                    GraphDocument graph = draft.Read(serialization);
                    var document = new ShaderGraphDocument();
                    document.SetTarget(graph, "tests.script-target", serialization, context);
                    ShaderGraphEdit edit = draft.CreateEdit(graph, "Edit Shader source", serialization);
                    return StructuredRequest(action, edit, []);
                }

                public EditorActionRequest SaveSource(EditorActionDescriptor action, AssetDraftAssignment draft)
                    => new(EditorDocumentActionIDs.SAVE, action.argumentContract, $"\"{draft.documentID}\"",
                        expectedGeneration: action.generation);

                public EditorActionRequest Edit<T>(
                    EditorActionDescriptor action,
                    AssetSerializationServices services,
                    AssetDraftAssignment draft,
                    T settings
                ) where T : class, ISerializable
                {
                    RenderPipelineAsset candidate = m_sources.Import<RenderPipelineAsset>(draft.data, services, out _);
                    candidate.pipelineState = new SerializedRenderExtensionState(services.CaptureProperties(settings));
                    draft.data = m_sources.Export(candidate, services);
                    var edit = new AssetDraftEdit { entries = [draft] };
                    return StructuredRequest(action, edit, []);
                }
            }

            [ShaderPreviewProvider("tests.preview")]
            public sealed class PreviewProbe : ShaderPreviewProvider
            {
                public override EditorViewportLayer CreateLayer(ShaderPreviewContext context)
                {
                    var frame = new RenderFrameData();
                    frame.Set(new("tests.preview"), context);
                    return new("tests.preview", null, frame, 0);
                }
                public static bool Resolve(IRenderResourceService resources, ShaderPreviewContext context)
                    => resources.TryResolveMaterialArtifact(context.resourceID, context.artifact, context.material,
                        new("tests.preview"), new("draw"), ShaderProgramKind.Raster, null, null, context.diagnostics, out _);
            }

            public sealed class ShaderNodeProbe : IShaderNodeCompiler
            {
                public string definitionID => "tests.shader-node-probe";
                public IReadOnlyList<ShaderNodePort> GetPorts(ShaderNodeDescriptionContext context)
                    => [new("value", ShaderSourceType.Atomic("float"), GraphPortDirection.Output)];
                public IReadOnlyDictionary<string, ShaderIrValue> Lower(ShaderNodeLoweringContext context)
                    => new Dictionary<string, ShaderIrValue> { ["value"] = context.builder.Constant(0.5f) };
            }

            [ShaderTarget("tests.script-target")]
            public sealed class ShaderTargetProbe : ShaderTarget
            {
                private readonly ShaderGraphTemplates m_templates = new();

                public override GraphDocument Expand(ShaderTargetContext context, CancellationToken cancellationToken)
                    => m_templates.CreateRaster(context.serialization, context.references);
            }

            [ShaderGraphTemplate("tests.script-template", "Script Surface")]
            public sealed class ShaderTemplateProbe : ShaderGraphTemplate
            {
                public override GraphDocument Create(SerializationRegistry serialization, SerializationContext context)
                {
                    var templates = new ShaderGraphTemplates();
                    var document = new ShaderGraphDocument();
                    var bindings = new ShaderGraphBindings();
                    GraphDocument graph = templates.CreateRaster(serialization, context);
                    var property = new ShaderPropertyID("gain");
                    ShaderParameterPresentation.Write(graph, property, new ShaderParameterPresentation
                    {
                        group = "Surface",
                        description = "Preview gain",
                        hasRange = true,
                        minimum = 0,
                        maximum = 2
                    }, serialization, context);
                    ShaderParameterPresentation gain = ShaderParameterPresentation.Read(graph, property, serialization, context);
                    if (!gain.hasRange || gain.maximum != 2) throw new System.InvalidOperationException();
                    document.SetTarget(graph, "tests.script-target", serialization, context);
                    return bindings.RemoveNodes(graph, [], serialization, context);
                }
            }

            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.Contains(result.moduleDeployments, static request => request.scope == AssemblyScope.Editor);
        m_fixture.compiler.GenerateProjectFiles();
        Assert.True(ContainsShaderApi("Inno.EditorScripts.csproj"));
        Assert.False(ContainsShaderApi("Inno.GameScripts.csproj"));
        bool ContainsShaderApi(string project)
        {
            XDocument document = XDocument.Load(Path.Combine(m_fixture.projectRoot, project));
            foreach (XElement element in document.Descendants("HintPath"))
            {
                string path = Path.GetFullPath(element.Value, m_fixture.projectRoot);
                using FileStream stream = File.OpenRead(path);
                using var executable = new PEReader(stream);
                MetadataReader metadata = executable.GetMetadataReader();
                if (metadata.TypeDefinitions.Any(handle =>
                {
                    TypeDefinition type = metadata.GetTypeDefinition(handle);
                    return metadata.GetString(type.Namespace) == "InnoEditor.Rendering.Shaders"
                           && metadata.GetString(type.Name) == "IShaderNodeCompiler";
                })) {
                    return true;
                }
            }

            return false;
        }
    }

    [Fact]
    public void UserStaticImportsKeepTheirBindingWhenNativeApiNamespacesAreIntroduced()
    {
        m_fixture.Write("StaticNames.editor.cs", """
            using System;
            using InnoEditor.Rendering.Shaders;
            using static Inno.StaticNames.Helpers;
            namespace Inno.StaticNames;
            public static class Helpers
            {
                public static ShaderGraphInputSettings Input() => new();
                public static T Settings<T>(T value) => value;
            }
            public sealed class Consumer
            {
                public ShaderGraphInputSettings Build() => Input();
                public Func<ShaderGraphInputSettings> Factory() => Input;
                public int Value() => Settings<int>(7);
                public int Local()
                {
                    Func<int> Input = () => 9;
                    return Input();
                }
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Fact]
    public void RuntimeScriptsCannotReferenceShaderAuthoringIr()
    {
        m_fixture.Write("ShaderRuntimeLeak.cs", """
            using InnoEditor.Rendering.Shaders;
            public sealed class ShaderRuntimeLeak { public ShaderIrBuilder? builder; }
            """);
        Assert.False(m_fixture.Compile().success);
    }

    [Fact]
    public void RuntimeAndEditorSourcesProduceSeparateDeterministicArtifacts()
    {
        m_fixture.Write("ProjectBehavior.cs", """
            using InnoEngine.Scene;

            public sealed class ProjectBehavior : GameBehavior
            {
            }
            """);
        m_fixture.Write("ProjectTools.editor.cs", """
            using InnoEditor.Authoring;

            public sealed class ProjectTools
            {
                public AuthoringQuery? query { get; set; }
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.NotNull(result.outputDirectory);
        Assert.True(File.Exists(Path.Combine(result.outputDirectory!, "Inno.GameScripts.dll")));
        Assert.True(File.Exists(Path.Combine(result.outputDirectory!, "Inno.EditorScripts.dll")));
        Assert.NotEmpty(result.runtimeAssemblyPaths);
        Assert.Contains(result.moduleDeployments, static request => request.scope == AssemblyScope.Runtime);
        Assert.Contains(result.moduleDeployments, static request => request.scope == AssemblyScope.Editor);
    }

    [Fact]
    public void TestSourcesCompileIntoAnEditorOnlyAssemblyThatSeesGameAndEditorScripts()
    {
        m_fixture.Write("TestedBehavior.cs", """
            using InnoEngine.Scene;

            public sealed class TestedBehavior : GameBehavior
            {
            }
            """);
        m_fixture.Write("TestedTools.editor.cs", """
            public static class TestedTools
            {
                public static int Probe() => 1;
            }
            """);
        m_fixture.Write("TestedBehavior.test.cs", """
            using InnoEditor.Authoring;

            public sealed class TestedBehaviorTests
            {
                public AuthoringQuery? query { get; set; }

                public TestedBehavior? behavior { get; set; }

                public int probe => TestedTools.Probe();
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(File.Exists(Path.Combine(result.outputDirectory!, "Inno.TestScripts.dll")));
        ScriptCompilationResult deployment = m_fixture.CompileRuntimeDeployment();
        Assert.True(deployment.success, FormatDiagnostics(deployment));
        Assert.DoesNotContain(
            deployment.runtimeAssemblyPaths,
            static path => path.EndsWith("Inno.TestScripts.dll", StringComparison.Ordinal)
        );
        Assert.All(deployment.moduleDeployments, static request => Assert.Equal(AssemblyScope.Runtime, request.scope));
    }

    [Fact]
    public void ScriptApiTypeMatchingItsImplementationNamespaceRemainsCallable()
    {
        m_fixture.Write("AssetLookupProbe.cs", """
            using InnoEngine.Assets;
            using InnoEngine.Rendering;

            namespace Inno.Rendering2D;

            internal static class AssetLookupProbe
            {
                internal static bool TryResolve(AssetPath path, out MaterialAsset? asset)
                    => Assets.TryLoad(path, out asset);
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Fact]
    public void EditorPluginSettingsExtensionsCompileThroughLogicalNamespaces()
    {
        m_fixture.Write("SettingsProbe.editor.cs", """
            using InnoEditor.Settings;
            using InnoEngine.Serialization;
            using InnoEngine.Settings;

            [ProjectSettingPath("Project/Tests/Probe")]
            public sealed class SettingsProbeEditor : ProjectSettingEditor<SettingsProbe>
            {
                protected override void OnDraw(SettingsProbe setting)
                {
                }
            }

            public sealed class SettingsProbe : ISerializable
            {
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
    }

    [Fact]
    public void RuntimeDeploymentCompilationDoesNotCompileOrValidateEditorSources()
    {
        m_fixture.Write("RuntimeOnly.cs", "public sealed class RuntimeOnly { }");
        m_fixture.Write("BrokenTool.editor.cs", "this is deliberately invalid editor C#");
        ScriptCompilationResult result = m_fixture.CompileRuntimeDeployment();
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.NotNull(result.outputDirectory);
        Assert.True(File.Exists(Path.Combine(result.outputDirectory!, "Inno.GameScripts.dll")));
        Assert.False(File.Exists(Path.Combine(result.outputDirectory!, "Inno.EditorScripts.dll")));
        Assert.DoesNotContain(result.moduleDeployments, static request => request.scope == AssemblyScope.Editor);
        Assert.DoesNotContain(
            result.compiledAssemblyNames.Concat(result.reusedAssemblyNames),
            static assemblyName => assemblyName.Contains("Editor", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void EditorPresentationMetadataIsAuthoringOnlyWhileSerializationRemainsInPlayer()
    {
        m_fixture.Write("AttributedBehavior.cs", """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;
            using InnoEditor.Annotations;

            public sealed class CustomPresentationAttribute : InspectorPresentationAttribute
            {
            }

            [Icon(IconIDs.WAYPOINT)]
            public sealed class AttributedBehavior : GameBehavior
            {
                [SerializableProperty]
                [Header("Visual")]
                [Text("Persistent authoring text.")]
                [Tooltip("Authoring help only.")]
                [Range(0, 10)]
                [CustomPresentation]
                public int value { get; set; }
            }
            """);
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        XDocument project = XDocument.Load(Path.Combine(m_fixture.projectRoot, "Inno.GameScripts.csproj"));
        string apiPath = Assert.Single(
            project.Descendants("HintPath").Select(static reference => reference.Value),
            static path => Path.GetFileName(path) == "Inno.ScriptApi.Runtime.dll"
        );
        using (FileStream apiStream = File.OpenRead(Path.GetFullPath(apiPath, m_fixture.projectRoot)))
        using (var apiReader = new PEReader(apiStream))
        {
            MetadataReader ide = apiReader.GetMetadataReader();
            Assert.Contains(ide.TypeDefinitions, handle =>
            {
                TypeDefinition type = ide.GetTypeDefinition(handle);
                return ide.GetString(type.Namespace) == "InnoEditor.Annotations"
                       && ide.GetString(type.Name) == nameof(IconAttribute);
            });
            TypeDefinitionHandle iconIDs = Assert.Single(ide.TypeDefinitions, handle =>
            {
                TypeDefinition type = ide.GetTypeDefinition(handle);
                return ide.GetString(type.Namespace) == "InnoEditor.Annotations"
                       && ide.GetString(type.Name) == nameof(IconIDs);
            });
            Assert.Contains(
                ide.GetTypeDefinition(iconIDs).GetFields(),
                handle => ide.GetString(ide.GetFieldDefinition(handle).Name) == nameof(IconIDs.WAYPOINT)
            );
        }
        using ScriptReloadHost reload = m_fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult authoring = m_fixture.CompilePending(reload);
        Assert.True(authoring.success, FormatDiagnostics(authoring));
        Assert.True(reload.ApplyPendingReload());
        string authoringAssembly = Path.Combine(authoring.outputDirectory!, "Inno.GameScripts.dll");
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(IconAttribute)));
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(HeaderAttribute)));
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(TextAttribute)));
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(TooltipAttribute)));
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(RangeAttribute)));
        Assert.True(ContainsCustomAttribute(authoringAssembly, "CustomPresentationAttribute"));
        Assert.True(ContainsCustomAttribute(authoringAssembly, nameof(SerializablePropertyAttribute)));
        ScriptCompilationResult player = m_fixture.CompileRuntimeDeployment();
        Assert.True(player.success, FormatDiagnostics(player));
        string playerAssembly = Path.Combine(player.outputDirectory!, "Inno.GameScripts.dll");
        Assert.False(ContainsCustomAttribute(playerAssembly, nameof(IconAttribute)));
        Assert.False(ContainsCustomAttribute(playerAssembly, nameof(HeaderAttribute)));
        Assert.False(ContainsCustomAttribute(playerAssembly, nameof(TextAttribute)));
        Assert.False(ContainsCustomAttribute(playerAssembly, nameof(TooltipAttribute)));
        Assert.False(ContainsCustomAttribute(playerAssembly, nameof(RangeAttribute)));
        Assert.False(ContainsCustomAttribute(playerAssembly, "CustomPresentationAttribute"));
        Assert.True(ContainsCustomAttribute(playerAssembly, nameof(SerializablePropertyAttribute)));
        using FileStream stream = File.OpenRead(playerAssembly);
        using var executable = new PEReader(stream);
        MetadataReader metadata = executable.GetMetadataReader();
        Assert.DoesNotContain(
            metadata.AssemblyReferences,
            handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name).Contains("Editor", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            metadata.TypeDefinitions,
            handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name) == "CustomPresentationAttribute"
        );
    }

    [Fact]
    public void RuntimeDeploymentBindsToTargetPlayerAssembliesAndInvalidatesItsCache()
    {
        m_fixture.Write("TargetBoundBehavior.cs", """
            using InnoEngine.Scene;

            public sealed class TargetBoundBehavior : GameBehavior
            {
            }
            """);
        string targetRuntime = m_fixture.CreateDeploymentRuntime();
        ScriptCompilationResult first = m_fixture.CompileRuntimeDeployment(targetRuntime);
        Assert.True(first.success, FormatDiagnostics(first));
        File.Delete(Path.Combine(targetRuntime, "Inno.Scene.dll"));
        ScriptCompilationResult second = m_fixture.CompileRuntimeDeployment(targetRuntime);
        Assert.False(second.success);
        Assert.Contains(second.diagnostics, static diagnostic => diagnostic.severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void CompilationWideUsingDirectiveIsRejected()
    {
        m_fixture.Write("ForbiddenUsing.cs", """
            global using InnoEngine.Scene;

            public sealed class ForbiddenUsingBehavior : GameBehavior
            {
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.False(result.success);
        Assert.Contains(result.diagnostics, static diagnostic => diagnostic.id == "INNO2003");
    }

    [Fact]
    public void RuntimeApiExposesOnlyGameBehaviorAsTheEnabledLifecycleBase()
    {
        m_fixture.Write("RemovedBehaviorBase.cs", """
            using InnoEngine.Scene;

            public sealed class RemovedBehaviorBase : Behavior
            {
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.False(result.success);
        Assert.Contains(result.diagnostics, static diagnostic => diagnostic.id == "CS0246");
    }

    [Fact]
    public void InputActionsAndBindingEditsUseTheirDeclaredScriptScopes()
    {
        m_fixture.Write("InputActionProbe.cs", """
            using InnoEngine.Input;

            public static class InputActionProbe
            {
                public static bool Tapped()
                    => Input.actions.TryGetAction("confirm", out InputActionState action) && action.pressed;
            }
            """);
        const string EDIT = """
            using InnoEditor.Assets;
            using InnoEditor.PlayMode;

            public static class InputEditProbe
            {
                public static InputBindingEdit Build(EditorInputMonitor monitor)
                    => new() { actionID = monitor.edges[0].actionID };
            }
            """;
        m_fixture.Write("InputEditProbe.cs", EDIT);
        ScriptCompilationResult runtimeResult = m_fixture.Compile();
        Assert.False(runtimeResult.success);
        m_fixture.Move("InputEditProbe.cs", "InputEditProbe.editor.cs");
        ScriptCompilationResult editorResult = m_fixture.Compile();
        Assert.True(editorResult.success, FormatDiagnostics(editorResult));
        ScriptCompilationResult playerResult = m_fixture.CompileRuntimeDeployment();
        Assert.True(playerResult.success, FormatDiagnostics(playerResult));
    }

    [Fact]
    public void IsolatedEditorModulesResolveStartupDependenciesInTheAuthoringWorker()
    {
        m_fixture.Write("Modules.editor.cs", """
            using InnoEditor.Authoring;
            using InnoEditor.Interactions;

            [EditorModule("test.consumer", order = -10)]
            public sealed class Consumer : EditorModule
            {
                protected override void OnStart(EditorContext context) => context.modules.Get<Provider>();
            }

            [EditorModule("test.provider")]
            public sealed class Provider : EditorModule
            {
                internal static int frames;
                internal static bool matches;

                protected override void OnUpdate(EditorContext context)
                {
                    frames++;
                    matches = context.frame.deltaTime == 0.25f && context.frame.totalTime == 9f && context.isFocused;
                }
            }

            public sealed class FrameQuery : IAuthoringTextQuery
            {
                public AuthoringTextQuery query => new("test.frame", "Reads the latest editor frame.");

                public string Capture() => $"{Provider.frames}/{Provider.matches}";
            }
            """);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        IReadOnlyList<AuthoringModule> modules = reload.authoring.manifest!.modules;
        Assert.Equal(["test.provider", "test.consumer"], modules.Select(static module => module.id));
        Assert.Equal("test.provider", Assert.Single(modules[1].dependencies!));

        using EditorInteractionRuntime runtime = CreateAuthoringWorkbench(reloads);
        runtime.Start();
        IEditorQueries queries = runtime.interactions;
        var request = new EditorQueryRequest(Assert.Single(queries.DescribeQueries("test.frame")).query);
        Assert.Equal("0/False", ReadQuery(queries, request));
        runtime.Update(new EditorFrame(0.125f, 8.75f, false));
        runtime.Update(new EditorFrame(0.25f, 9f, true));
        Assert.Equal("2/True", ReadQuery(queries, request));
        Assert.Equal("2/True", ReadQuery(queries, request));
        runtime.Update(new EditorFrame(0.125f, 9.125f, false));
        Assert.Equal("3/False", ReadQuery(queries, request));
    }

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public void IsolatedEditorModuleFaultStopsItsConsumersAndReportsOnce()
    {
        m_fixture.Write("Fault.editor.cs", """
            using InnoEditor.Authoring;
            using InnoEditor.Interactions;

            [EditorModule("test.consumer")]
            public sealed class Consumer : EditorModule
            {
                internal static int calls;
                protected override void OnStart(EditorContext context) => context.modules.Get<Provider>();
                protected override void OnUpdate(EditorContext context) => calls++;
            }
            [EditorModule("test.provider")]
            public sealed class Provider : EditorModule
            {
                internal static int calls;
                protected override void OnUpdate(EditorContext context)
                {
                    calls++;
                    throw new System.InvalidOperationException("isolated provider failure");
                }
            }
            [EditorModule("test.healthy")]
            public sealed class Healthy : EditorModule
            {
                internal static int calls;
                protected override void OnUpdate(EditorContext context) => calls++;
            }
            public sealed class FrameQuery : IAuthoringTextQuery
            {
                public AuthoringTextQuery query => new("test.frame", "Reads callback counts.");
                public string Capture() => $"{Provider.calls}/{Consumer.calls}/{Healthy.calls}";
            }
            """);
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult result = m_fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = CreateAuthoringWorkbench(reloads);
        runtime.Start();
        IEditorQueries queries = runtime.interactions;
        var request = new EditorQueryRequest(Assert.Single(queries.DescribeQueries("test.frame")).query);
        runtime.Update(new EditorFrame());
        runtime.Update(new EditorFrame());
        Assert.Equal("1/0/2", ReadQuery(queries, request));
        reload.ReconcileInputs();
        Assert.Contains(
            m_fixture.host.diagnostics.Capture().SelectMany(report => report.diagnostics),
            item => item.code == "INNO-EXT-UPDATE" && item.message.Contains("test.provider", StringComparison.Ordinal)
        );
        Assert.False(reload.isCompilationPending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("ProcessIsolation", "Required")]
    public void StalledEditorRequestRetiresTheWorkerAndAllowsReplacement(bool action)
    {
        m_fixture.Write(
            "Stalled.editor.cs",
            action
            ? """
            using InnoEditor.Authoring;

            public sealed class Stalled : IAuthoringAction
            {
                public AuthoringAction action => new("test.stalled", "Stall");
                public string Execute(AuthoringActionInput input)
                {
                    System.Threading.Thread.Sleep(30000);
                    return "";
                }
            }
            """
            : """
            using InnoEditor.Interactions;

            [EditorModule("test.stalled")]
            public sealed class Stalled : EditorModule
            {
                protected override void OnUpdate(EditorContext context) => System.Threading.Thread.Sleep(30000);
            }
            """
        );
        var reloads = new EditorReloadCoordinator();
        using ScriptReloadHost reload = m_fixture.CreateReloadHost(reloads);
        reload.Start();
        ScriptCompilationResult first = m_fixture.CompilePending(reload);
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(reload.ApplyPendingReload());
        using EditorInteractionRuntime runtime = CreateAuthoringWorkbench(reloads);
        runtime.Start();
        Assert.Equal(1, reload.authoring.workerCount);
        using Process stalled = Process.GetProcessById(Assert.IsType<int>(reload.authoring.processID));
        if (action)
        {
            Task<string> pending = reload.authoring.InvokeAsync(
                reload.authoring.manifest!.revision,
                "test.stalled",
                new AuthoringActionInput(0, false, null)
            );
            AggregateException failure = Assert.Throws<AggregateException>(() =>
            {
                _ = pending.Wait(TimeSpan.FromSeconds(5));
            });
            Assert.IsType<TimeoutException>(failure.GetBaseException());
        }
        else
        {
            runtime.Update(new EditorFrame(0.1f, 1f, true));
        }
        Assert.True(stalled.WaitForExit(10_000));
        Assert.True(
            SpinWait.SpinUntil(() =>
            {
                runtime.Update(new EditorFrame(0.1f, 1.1f, true));
                return reload.authoring.manifest is null;
            }, TimeSpan.FromSeconds(5))
        );
        Assert.True(SpinWait.SpinUntil(() => reload.authoring.retirement.IsCompletedSuccessfully, TimeSpan.FromSeconds(12)));
        Assert.Equal(0, reload.authoring.workerCount);

        m_fixture.Write("Stalled.editor.cs", "public sealed class Replacement {}");
        ScriptCompilationResult replacement = m_fixture.CompilePending(reload);
        Assert.True(replacement.success, FormatDiagnostics(replacement));
        Assert.True(reload.ApplyPendingReload());
        Assert.Empty(reload.authoring.manifest!.modules);
    }

    [Fact]
    public void ModuleScriptsCannotTransferArbitraryDisposablesToTheEngine()
    {
        m_fixture.Write("Ownership.editor.cs", """
            using InnoEditor.Interactions;
            using InnoEngine.Runtime;

            public abstract class Shared : EngineHost
            {
                protected void Register(System.IDisposable resource) => Own(resource);
            }
            public abstract class World : RuntimeModule
            {
                protected void Register(System.IDisposable resource) => Own(resource);
            }
            public abstract class Tool : EditorModule
            {
                protected override void OnDispose() {}
                protected void Register(System.IDisposable resource) => Own(resource);
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.False(result.success);
        Assert.Contains(result.diagnostics, item => item.id == "CS0246" && item.message.Contains("EngineHost", StringComparison.Ordinal));
        Assert.Equal(3, result.diagnostics.Count(item => item.id == "CS0103" && item.message.Contains("Own", StringComparison.Ordinal)));
        Assert.Contains(result.diagnostics, item => item.id == "CS0115" && item.message.Contains("OnDispose", StringComparison.Ordinal));
    }

    [Fact]
    public void AuthoringSourcesCannotAccessDesktopInteractionServices()
    {
        m_fixture.Write("Legacy.editor.cs", """
            using InnoEditor.Interactions;
            using InnoEditor.Assets;
            using InnoEditor.Settings;
            using InnoEditor.Rendering;
            using InnoEditor.Shaders;
            using InnoEditor.Scene;

            public abstract class HostDocuments
            {
                public abstract ShaderDocuments Shaders();
                public abstract ShaderDocument Open();
                public abstract ShaderGraphDefinitions Definitions();
                public abstract MaterialDocuments Materials();
                public abstract PipelineDocuments Pipelines();
                public abstract DataAssetDocuments Data();
                public abstract AssetImportSettingsEdits Importers();
                public abstract SceneAuthoringClient Transport();
                public abstract ScenePropertyObservation Observation();
                public abstract ElementEditorProperty RawField();
                public abstract AssetEditorContext Assets();
                public abstract IEditorActions Actions();
                public abstract EditorDocumentProvider Provider();
                public abstract EditorShortcutContext Shortcut();
            }
            public abstract class HostPanel : EditorContentPanel {}
            public abstract class HostImporter : AssetImporter {}
            public abstract class HostInspector : EditorInspector {}
            public abstract class HostHandler : EditorHistoryHandler {}
            public abstract class HostSetting : EditorSetting {}
            public abstract class HostAction : EditorAction {}
            public abstract class HostQuery : EditorQuery {}
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.False(result.success);
        string[] removed =
        [
            "ShaderDocuments",
            "ShaderDocument",
            "ShaderGraphDefinitions",
            "MaterialDocuments",
            "PipelineDocuments",
            "DataAssetDocuments",
            "AssetImportSettingsEdits",
            "SceneAuthoringClient",
            "ScenePropertyObservation",
            "ElementEditorProperty",
            "AssetEditorContext",
            "EditorContentPanel",
            "IEditorActions",
            "EditorDocumentProvider",
            "EditorShortcutContext",
            "AssetImporter",
            "EditorInspector",
            "EditorHistoryHandler",
            "EditorSetting",
            "EditorAction",
            "EditorQuery"
        ];
        foreach (string name in removed)
        {
            Assert.Contains(
                result.diagnostics,
                item => (
                    item.id == "CS0246" && (item.message.Contains($"'{name}'", StringComparison.Ordinal)
                                            || item.message.Contains($"“{name}”", StringComparison.Ordinal))
                )
            );
        }
    }

    [Fact]
    public void RuntimeSourceCannotReferenceEditorApiButEditorSourceCan()
    {
        const string SOURCE = """
            using InnoEditor.Authoring;

            public sealed class EditorApiProbe
            {
                public AuthoringQuery? query { get; set; }
            }
            """;
        m_fixture.Write("EditorApiProbe.cs", SOURCE);
        ScriptCompilationResult runtimeResult = m_fixture.Compile();
        Assert.False(runtimeResult.success);
        m_fixture.Move("EditorApiProbe.cs", "EditorApiProbe.editor.cs");
        ScriptCompilationResult editorResult = m_fixture.Compile();
        Assert.True(editorResult.success, FormatDiagnostics(editorResult));
    }

    [Fact]
    public void AdditionalAttachableTypeWithoutCanonicalSourceFailsCompilation()
    {
        m_fixture.Write("PrimaryProbe.cs", """
            using InnoEngine.Scene;

            public sealed class PrimaryProbe : GameBehavior
            {
            }

            public sealed class SecondaryProbe : GameBehavior
            {
            }
            """);
        ScriptCompilationResult result = m_fixture.Compile();
        Assert.False(result.success);
        Assert.Contains(
            result.diagnostics,
            static diagnostic => (
                diagnostic.id == "INNO2001"
                && diagnostic.severity == DiagnosticSeverity.Error
                && diagnostic.message.Contains("SecondaryProbe", StringComparison.Ordinal)
            )
        );
    }

    [Fact]
    public void CachedCompilationReplaysWarningsAndReusesTheGeneration()
    {
        m_fixture.Write("CachedWarningProbe.cs", "public sealed class CachedWarningProbe { private int unused; }");
        ScriptCompilationResult first = m_fixture.Compile();
        ScriptCompilationResult second = m_fixture.Compile();
        Assert.True(first.success, FormatDiagnostics(first));
        Assert.True(second.success, FormatDiagnostics(second));
        ScriptDiagnostic firstWarning = Assert.Single(
            first.diagnostics,
            static diagnostic => diagnostic.id == "CS0169" && diagnostic.severity == DiagnosticSeverity.Warning
        );
        Assert.Contains(second.diagnostics, diagnostic => diagnostic == firstWarning);
        Assert.Equal(first.outputDirectory, second.outputDirectory);
        Assert.NotEmpty(second.reusedAssemblyNames);
    }

    [Fact]
    public void CompilerProgressIsMonotonicAndIncludesStageTimings()
    {
        m_fixture.Write("ProgressProbe.cs", "public sealed class ProgressProbe { }");
        var progress = new ProgressRecorder();
        ScriptCompilationResult result = m_fixture.Compile(progress);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.NotEmpty(progress.values);
        Assert.All(progress.values, static value => Assert.InRange(value.fraction, 0f, 1f));
        Assert.True(
            progress.values.Zip(progress.values.Skip(1), static (
                left,
                right
            ) => right.fraction >= left.fraction).All(static value => value)
        );
        Assert.NotEmpty(result.stageTimings);
        Assert.All(result.stageTimings, static timing => Assert.True(timing.elapsed >= TimeSpan.Zero));
    }

    [Fact]
    public void PreCanceledCompilationDoesNotPublishAnArtifactGeneration()
    {
        m_fixture.Write("CanceledProbe.cs", "public sealed class CanceledProbe { }");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => m_fixture.Compile(cancellationToken: cancellation.Token));
        string artifactRoot = Path.Combine(m_fixture.projectRoot, "Library", "Artifacts", "ScriptAssemblies");
        Assert.True(!Directory.Exists(artifactRoot) || !Directory.EnumerateDirectories(artifactRoot).Any());
    }

    [Fact]
    public void LogicalDocumentationProjectsNamespacesWithoutLosingMemberDescriptions()
    {
        m_fixture.compiler.GenerateProjectFiles();
        XDocument project = XDocument.Load(Path.Combine(m_fixture.projectRoot, "Inno.GameScripts.csproj"));
        XElement[] members = project
            .Descendants("HintPath")
            .Select(reference => Path.ChangeExtension(Path.GetFullPath(reference.Value, m_fixture.projectRoot), ".xml"))
            .Where(File.Exists)
            .SelectMany(path => XDocument.Load(path).Descendants("member"))
            .ToArray();
        XElement manager = Assert.Single(members.Where(member => member.Attribute("name")?.Value == "T:InnoEngine.Scene.World"));
        Assert.Contains("scene operations", manager.Element("summary")!.Value, StringComparison.Ordinal);
        Assert.Contains(manager.Descendants("see"), reference => reference.Attribute("cref")?.Value == "T:InnoEngine.Scene.SceneWorld");
        Assert.Contains(
            members,
            member => (
                member.Attribute("name")?.Value == "P:InnoEngine.Scene.World.activeScene"
                && member.Element("summary")?.Value.Contains("active scene", StringComparison.Ordinal) == true
            )
        );
        Assert.DoesNotContain(
            members,
            member => member.Attribute("name")?.Value.StartsWith("T:Inno.Scene.", StringComparison.Ordinal) == true
        );
    }

    [Fact]
    public void GenerateProjectFilesUsesTheSameRuntimeAndEditorClassification()
    {
        m_fixture.Write("Runtime.cs", "using InnoEngine.Scene; public sealed class RuntimeScript : GameBehavior { }");
        m_fixture.Write("Tools.editor.cs", "public sealed class EditorScript { }");
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        string gameProject = File.ReadAllText(Path.Combine(m_fixture.projectRoot, "Inno.GameScripts.csproj"));
        string editorProject = File.ReadAllText(Path.Combine(m_fixture.projectRoot, "Inno.EditorScripts.csproj"));
        Assert.Contains("Compile Include=\"Assets/Runtime.cs\"", gameProject);
        Assert.DoesNotContain("Tools.editor.cs", gameProject);
        Assert.Contains("Compile Include=\"Assets/Tools.editor.cs\"", editorProject);
        Assert.Contains("Inno.GameScripts.csproj", editorProject);
        Assert.DoesNotContain("<Compile Include=\"Library", gameProject);
        Assert.True(File.Exists(Path.Combine(m_fixture.projectRoot, "InnoProject.sln")));
    }

    [Fact]
    public void ProjectTildeDirectoriesRemainBrowsableAndParticipateInAuthoringCompilation()
    {
        m_fixture.Write("Runtime.cs", "using InnoEngine.Scene; public sealed class RuntimeScript : GameBehavior { }");
        m_fixture.Write("~Examples/Example.cs", "using InnoEngine.Scene; public sealed class ExampleScript : GameBehavior { }");
        m_fixture.Rescan();
        Assert.True(m_fixture.assets.TryGetFileSystemEntry(AssetPath.Project("~Examples"), out AssetFileEntry tildeRoot));
        Assert.False(tildeRoot.isSample);
        Assert.False(tildeRoot.isSampleContent);
        Assert.True(m_fixture.assets.TryGetFileSystemEntry(AssetPath.Project("~Examples/Example.cs"), out AssetFileEntry tildeSource));
        Assert.False(tildeSource.isSampleContent);
        Assert.True(m_fixture.assets.TryGetInfo(AssetPath.Project("~Examples/Example.cs"), out _));
        ScriptCompilationResult compilation = m_fixture.Compile();
        Assert.True(compilation.success, FormatDiagnostics(compilation));
        m_fixture.compiler.GenerateProjectFiles();
        string gameProject = File.ReadAllText(Path.Combine(m_fixture.projectRoot, "Inno.GameScripts.csproj"));
        Assert.Contains("Compile Include=\"Assets/Runtime.cs\"", gameProject);
        Assert.Contains("Compile Include=\"Assets/~Examples/Example.cs\"", gameProject);
    }

    [Fact]
    public void IdeProjectionUsesPluginMetadataReferencesWithoutExtraProjects()
    {
        using var fixture = new ScriptingFixture(WriteProjectionPlugin);
        fixture.Write("UsesProjectionPlugin.cs", """
            using ProjectionPlugin;

            public sealed class UsesProjectionPlugin
            {
                public ProjectionRuntime? runtime { get; set; }
            }
            """);
        string staleProject = Path.Combine(fixture.projectRoot, "Inno.Plugin.Stale.csproj");
        File.WriteAllText(staleProject, "stale");
        ScriptCompilationResult result = fixture.Compile();
        fixture.compiler.GenerateProjectFiles();
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.False(File.Exists(staleProject));
        Assert.False(File.Exists(Path.Combine(fixture.projectRoot, "Inno.Plugin.TestsProjection.csproj")));
        string solution = File.ReadAllText(Path.Combine(fixture.projectRoot, "InnoProject.sln"));
        Assert.DoesNotContain("Inno.Plugin.TestsProjection", solution, StringComparison.Ordinal);
        string gameProject = File.ReadAllText(Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj"));
        Assert.Contains("Inno.Plugin.TestsProjection.dll", gameProject, StringComparison.Ordinal);
        Assert.DoesNotContain("ProjectReference Include=\"Inno.Plugin.TestsProjection.csproj\"", gameProject);
    }

    [Fact]
    public void PluginAssemblyNamesCapitalizeLettersAfterDigits()
    {
        using var fixture = new ScriptingFixture(WriteDigitSuffixPlugin);
        ScriptCompilationResult result = fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        string[] pluginAssemblies = result.runtimeAssemblyPaths
            .Select(Path.GetFileName)
            .Where(static name => name!.StartsWith("Inno.Plugin.", StringComparison.Ordinal))
            .Select(static name => name!)
            .ToArray();
        Assert.Contains("Inno.Plugin.TestsRender2D3X.dll", pluginAssemblies);
    }

    [Fact]
    public void SourceArtifactsAreCatalogedButRuntimeExportContainsNoSourceFiles()
    {
        m_fixture.Write("Scripts/Tracked.cs", "using InnoEngine.Scene; public sealed class Tracked : GameBehavior { }");
        ScriptCompilationResult result = m_fixture.Compile();
        string contentRoot = Path.Combine(m_fixture.projectRoot, "RuntimeContent");
        AssetRuntimeContentInfo exported = m_fixture.assets.ExportRuntimeArtifacts(contentRoot);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(m_fixture.assets.TryGetInfo(AssetPath.Project("Scripts/Tracked.cs"), out AssetInfo? info));
        Assert.NotNull(info);
        Assert.Equal("inno.editor.csharp-script", info.importerID);
        Assert.True(m_fixture.assets.TryGetArtifact(info.persistentID, "source", out AssetArtifactInfo? source));
        Assert.NotNull(source);
        using (ArtifactLease encoded = m_fixture.assets.AcquireArtifact(info.persistentID, "source"))
        {
            Assert.NotEmpty(encoded.ReadAllBytes());
        }
        Assert.Equal(0, exported.assetCount);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories),
            static path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void FailedResultHasNoActivationOrRuntimeArtifacts()
    {
        ScriptCompilationResult result = ScriptCompilationResult.Failure(
            new ScriptDiagnostic("INNO-TEST", DiagnosticSeverity.Error, "Injected compilation failure.", filePath: null, line: 0, column: 0)
        );
        Assert.False(result.success);
        Assert.Null(result.outputDirectory);
        Assert.Empty(result.moduleDeployments);
        Assert.Empty(result.runtimeAssemblyPaths);
        Assert.Empty(result.compiledAssemblyNames);
        Assert.Empty(result.reusedAssemblyNames);
    }

    // The reload host already owns this project's script worker. A second scripting module
    // would compile the same files again and reserve another slot in the shared worker budget.
    private EditorInteractionRuntime CreateAuthoringWorkbench(EditorReloadCoordinator reloads)
        => new(
            new EditorContext(m_fixture.projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_fixture.host.types,
            m_fixture.host.logs,
            [reloads, m_fixture.host.serialization, m_fixture.host.diagnostics],
            moduleIDs: []
        );

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AssetPath InvokePublicPathProbe(
        string assemblyPath,
        string method = "Resolve"
    ) {
        var lifetime = new AssemblyLoadContext("source-local-path-test", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
            Assembly assembly = lifetime.LoadFromStream(stream);
            Func<AssetPath> resolve = assembly.GetType("SourceLocalPathProbe", throwOnError: true)!.GetMethod(
                method,
                BindingFlags.Public | BindingFlags.Static
            )!.CreateDelegate<Func<AssetPath>>();
            return resolve();
        }
        finally
        {
            lifetime.Unload();
        }
    }

    private static void WriteProjectionPlugin(
        string projectRoot,
        SerializationRegistry serialization
    ) {
        const string SOURCE = """
            using InnoEngine.Scene;

            namespace ProjectionPlugin;

            public sealed class ProjectionRuntime : GameBehavior
            {
            }
            """;
        WritePluginPackage(
            projectRoot,
            "projection.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.projection", displayName = "Projection Plugin" },
            new Dictionary<string, byte[]>
            {
                ["Assets/ProjectionRuntime.cs"] = Encoding.UTF8.GetBytes(SOURCE),
                ["Assets/ProjectionRuntime.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
            }
        );
    }

    private static void WriteDigitSuffixPlugin(
        string projectRoot,
        SerializationRegistry serialization
    ) {
        const string SOURCE = """
            using InnoEngine.Scene;

            namespace DigitSuffixPlugin;

            public sealed class DigitSuffixRuntime : GameBehavior
            {
            }
            """;
        WritePluginPackage(
            projectRoot,
            "digit-suffix.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.render2d-3x", displayName = "Digit Suffix Plugin" },
            new Dictionary<string, byte[]>
            {
                ["Assets/DigitSuffixRuntime.cs"] = Encoding.UTF8.GetBytes(SOURCE),
                ["Assets/DigitSuffixRuntime.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid())
            }
        );
    }

    private static bool ContainsCustomAttribute(
        string assemblyPath,
        string attributeTypeName
    ) {
        using FileStream stream = File.OpenRead(assemblyPath);
        using var portableExecutable = new PEReader(stream);
        MetadataReader metadata = portableExecutable.GetMetadataReader();
        foreach (CustomAttributeHandle handle in metadata.CustomAttributes)
        {
            CustomAttribute attribute = metadata.GetCustomAttribute(handle);
            string? typeName = attribute.Constructor.Kind switch
            {
                HandleKind.MemberReference => GetMemberReferenceDeclaringTypeName(metadata, (MemberReferenceHandle)attribute.Constructor),
                HandleKind.MethodDefinition => metadata.GetString(
                    metadata.GetTypeDefinition(
                        metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()
                    ).Name
                ),
                _ => null
            };
            if (string.Equals(typeName, attributeTypeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetMemberReferenceDeclaringTypeName(
        MetadataReader metadata,
        MemberReferenceHandle constructorHandle
    ) {
        MemberReference constructor = metadata.GetMemberReference(constructorHandle);
        return constructor.Parent.Kind switch
        {
            HandleKind.TypeReference => metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent).Name),
            HandleKind.TypeDefinition => metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)constructor.Parent).Name),
            _ => null
        };
    }

    private sealed class ProgressRecorder : IProgress<ScriptCompilationProgress>
    {
        public void Report(ScriptCompilationProgress value) => values.Add(value);

        internal List<ScriptCompilationProgress> values { get; } = [];
    }
}
