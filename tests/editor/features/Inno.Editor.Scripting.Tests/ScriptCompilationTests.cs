using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.IO;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Input.Runtime;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scene.Components;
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
    [InlineData("ExplicitRuntime.test.cs")]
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
            [RuntimeSubsystem("fixture.consumer", dependencies = ["fixture.controller"])]
            public sealed class Consumer : RuntimeSubsystem
            {
                private InputDeviceConnection? m_device;
                protected override void OnUpdate(RuntimeFrame frame) => m_device ??= Input.ConnectDevice("fixture.consumer");
                protected override void OnStop() => m_device?.Dispose();
            }
            """);
        using RuntimeSession session = fixture.host.CreateSession(new RuntimeSessionOptions
        {
            createSubsystems = _ =>
            [
                RuntimeSubsystemBinding.For(owner => new InputRuntime(new EventInputBackend(1), owner.identities, owner.events))
            ]
        });
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult result = fixture.CompilePending(reload);
        Assert.True(result.success, FormatDiagnostics(result));
        Assert.True(reload.ApplyPendingReload());
        Assert.Contains(session.subsystems.descriptors, static descriptor => descriptor.id.value == "fixture.controller");
        InputRuntime input = session.subsystems.GetRequiredSubsystem<InputRuntime>();
        Inno.Input.InputDeviceState Device(string typeID) => Assert.Single(input.snapshot.devices, device => device.typeID == typeID);
        session.Tick(0.016f);
        session.Tick(0.016f);
        Inno.Input.InputDeviceState connected = Device("fixture.two-knob");
        Inno.Input.InputDeviceState initialConsumer = Device("fixture.consumer");
        Assert.Equal(0.5, connected.controls["left"]);
        source = source.Replace("SetValue(\"left\", 0.5)", "SetValue(\"left\", 0.75)", StringComparison.Ordinal);
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult updated = fixture.CompilePendingPluginReload(reload);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        session.Tick(0.016f);
        session.Tick(0.016f);
        Inno.Input.InputDeviceState replacement = Device("fixture.two-knob");
        Inno.Input.InputDeviceState replacementConsumer = Device("fixture.consumer");
        Assert.NotEqual(initialConsumer.instance, replacementConsumer.instance);
        Assert.NotEqual(connected.instance, replacement.instance);
        Assert.Equal(0.75, replacement.controls["left"]);

        string workingSource = source;
        source = source.Replace("dependencies = [", "requiresRestart = true, dependencies = [", StringComparison.Ordinal);
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        Assert.True(fixture.CompilePendingPluginReload(reload).success);
        Exception exclusive = Assert.ThrowsAny<Exception>(() => reload.ApplyPendingReload());
        Assert.Contains("requires a host restart", exclusive.ToString(), StringComparison.Ordinal);
        CompleteUnloadVerification(reload);
        session.Tick(0.016f);
        Assert.Equal(replacement.instance, Device("fixture.two-knob").instance);
        Assert.Equal(replacementConsumer.instance, Device("fixture.consumer").instance);

        source = workingSource.Replace(
            "=> Console.WriteLine(\"Controller fixture activated.\")",
            "=> throw new InvalidOperationException(\"bad candidate\")",
            StringComparison.Ordinal
        );
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult bad = fixture.CompilePendingPluginReload(reload);
        Assert.True(bad.success, FormatDiagnostics(bad));
        Assert.ThrowsAny<Exception>(() => reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        session.Tick(0.016f);
        Assert.Equal(replacement.instance, Device("fixture.two-knob").instance);
        Assert.Equal(replacementConsumer.instance, Device("fixture.consumer").instance);
        File.Delete(Path.Combine(fixture.projectRoot, "Assets", "InputConsumer.cs"));
        fixture.assets.Rescan();
        File.Delete(Path.Combine(fixture.projectRoot, "Plugins", "controller.iplugin"));
        Assert.True(fixture.RefreshPlugins());
        Assert.True(fixture.CompilePendingPluginReload(reload).success);
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        session.Tick(0.016f);
        Assert.Empty(input.snapshot.devices);
        Assert.DoesNotContain(session.subsystems.descriptors, static descriptor => descriptor.id.value == "fixture.controller");
        Assert.Equal(0.5, connected.controls["left"]);
    }

    [Fact]
    public void InstalledScenePluginBindsCommittedMembersThroughTheProjectedSdk()
    {
        const string RUNTIME_SOURCE = """
            using InnoEngine.Scene;
            using InnoEngine.Serialization;

            public sealed class FixtureSceneComponent : GameComponent
            {
                [SerializableProperty]
                public int value { get; set; }
            }

            public sealed class FixtureSceneSystem : GameSystem
            {
                protected override void OnUpdate()
                {
                    foreach (FixtureSceneComponent component in GetComponents<FixtureSceneComponent>())
                    {
                        if (component.identity.runtimeIdentity is { } live &&
                            ReferenceEquals(component, SceneManager.FindCommitted<FixtureSceneComponent>(live)) &&
                            ReferenceEquals(component.gameObject,
                                SceneManager.FindCommitted<GameObject>(component.gameObject.identity.persistentID)))
                        {
                            component.value++;
                        }
                    }
                }
            }
            """;
        const string EDITOR_SOURCE = """
            using InnoEditor.Interactions;
            using InnoEditor.Scene;
            using InnoEngine.Scene;

            [EditorAction("fixture/inspect-scene", description = "Reads the current scene revision.")]
            public sealed class FixtureSceneAction(SceneQueries scenes) : EditorAction<GameObject>
            {
                protected override EditorActionResult Execute(EditorActionContext<GameObject> context)
                {
                    EditorObjectReference owner = EditorObjectReference.Capture(context.target.scene);
                    foreach (SceneObjectSnapshot view in scenes.GetObjects(owner))
                    {
                        if (view.reference.persistentID == context.target.identity.persistentID &&
                            scenes.IsHierarchyCurrent(view))
                        {
                            return EditorActionResult.Success(view.reference);
                        }
                    }
                    return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "No current scene member.");
                }
            }
            """;
        using var fixture = new ScriptingFixture(Install);
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        reload.Start();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        VerifyInstalledScenePlugin(fixture);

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
                ["Assets/SceneContract.cs"] = Encoding.UTF8.GetBytes(RUNTIME_SOURCE),
                ["Assets/SceneContract.cs.imeta"] = CreateScriptSourceMeta(serialization, Guid.NewGuid()),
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
                public static AssetPath Resolve() => Assets.LocalPath("Materials/Default.imaterial");
            }
            """);
        ScriptCompilationResult result = runtimeDeployment ? m_fixture.CompileRuntimeDeployment() : m_fixture.Compile();
        Assert.True(result.success, FormatDiagnostics(result));
        AssetPath path = InvokePublicPathProbe(Path.Combine(result.outputDirectory!, "Inno.GameScripts.dll"));
        Assert.Equal(AssetSourceID.project, path.source);
        Assert.Equal("Materials/Default.imaterial", path.localPath);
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
                        public static AssetPath Resolve() => Assets.LocalPath("Materials/Default.imaterial");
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
    }

    [Fact]
    public void SourceLocalAssetPathsPreserveCallerSemanticsInIdeReferencesAndProjectMapping()
    {
        m_fixture.Write("Nested,=Folder/SourceLocalPathProbe.cs", """
            using InnoEngine.Assets;
            public static class SourceLocalPathProbe
            {
                public static AssetPath Resolve() => Assets.LocalPath("Materials/Default.imaterial");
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

            [EditorShortcut("probe/shortcut", InnoEngine.Input.KeyCode.F9, arguments = typeof(ProbeShortcutArguments))]
            public sealed class ProbeShortcutBinding { }

            public sealed class ProbeShortcutArguments : EditorShortcutArguments
            {
                public override object Capture(EditorShortcutContext context) => context.area;
            }

            public static class PipelineSettingsProbe
            {
                public static IReadOnlyList<InnoEditor.Scene.SceneObjectSnapshot> ReadScene(
                    InnoEditor.Scene.SceneQueries queries,
                    EditorObjectReference scene
                ) => queries.GetObjects(scene);

                public static IReadOnlyList<InnoEditor.Scene.SceneTypeSnapshot> ReadComponentTypes(
                    InnoEditor.Scene.SceneQueries queries
                ) => queries.GetTypes(InnoEditor.Scene.SceneObjectKind.Component);

                public static EditorActionRequest ChangeProperty(
                    IEditorActions actions,
                    InnoEditor.Scene.SceneQueries queries,
                    EditorObjectReference target,
                    string json
                )
                {
                    InnoEditor.Scene.ScenePropertySnapshot property = queries.GetProperties(target)[0];
                    return actions.CreateRequest(InnoEditor.Scene.SceneActionIDs.SET_PROPERTY,
                        new InnoEditor.Scene.ScenePropertyAssignment
                        {
                            property = property.inspection.name,
                            valueContract = property.contracts[0].contract,
                            json = json
                        }, new[] { target });
                }

                public static EditorActionRequest StructuredRequest(
                    EditorActionDescriptor action,
                    string json,
                    IReadOnlyList<EditorObjectReference> targets
                ) => new EditorActionRequest(action.action, action.argumentContract, json, targets, expectedGeneration: action.generation);

                public static EditorActionResult SelectRange(
                    IEditorActions actions,
                    IReadOnlyList<EditorObjectReference> targets,
                    EditorSelectionRange range
                ) => actions.Execute(actions.CreateRequest("editor/select-range", range, targets));

                public static EditorActionResult CreateNode(
                    IEditorActions actions,
                    EditorObjectReference target,
                    ShaderNodeCreation creation
                ) => actions.Execute(actions.CreateRequest(ShaderActionIDs.CREATE_NODE, creation, new[] { target }));

                public static EditorActionResult ApplyEditorSettings(
                    IEditorActions actions,
                    InnoEditor.Settings.EditorSettingsEdit edit
                ) => actions.Execute(actions.CreateRequest(InnoEditor.Settings.SettingsActionIDs.APPLY_EDITOR, edit));

                public static EditorActionResult ApplyProjectSettings(
                    IEditorActions actions,
                    InnoEditor.Settings.ProjectSettingsEdit edit
                ) => actions.Execute(actions.CreateRequest(InnoEditor.Settings.SettingsActionIDs.APPLY_PROJECT, edit));

                public static EditorActionResult ApplyBuildSettings(
                    IEditorActions actions,
                    InnoEditor.Exporting.BuildSettingsEdits edits
                )
                {
                    InnoEditor.Exporting.BuildSettingsEdit edit = edits.Capture();
                    edit.value.gameProductName = "Probe";
                    edit.value.gameTarget = new InnoEditor.Build.BuildTargetID("tests-target");
                    edit.value.gameManagedDeployment = new InnoEditor.Build.Managed.ManagedDeploymentID("tests-deployment");
                    return actions.Execute(actions.CreateRequest(InnoEditor.Exporting.BuildSettingsActionIDs.APPLY, edit));
                }

                public static AssetImportSettingsRequest CaptureImporter(
                    AssetImportSettingsEdits edits,
                    ISerializable settings,
                    string fingerprint
                ) => edits.CaptureRequest(settings, fingerprint);

                public static EditorActionResult Reroute(
                    IEditorActions actions,
                    EditorObjectReference target,
                    ShaderRerouteCreation creation
                ) => actions.Execute(actions.CreateRequest(ShaderActionIDs.REROUTE, creation, new[] { target }));

                public static EditorActionResult CopyNodes(
                    IEditorActions actions,
                    EditorObjectReference target,
                    ShaderGraphSelection selection
                ) => actions.Execute(actions.CreateRequest(ShaderActionIDs.COPY, selection, new[] { target }));

                public static EditorActionResult PasteNodes(
                    IEditorActions actions,
                    EditorObjectReference target,
                    ShaderGraphPaste paste
                ) => actions.Execute(actions.CreateRequest(ShaderActionIDs.PASTE, paste, new[] { target }));

                public static IReadOnlyList<ShaderNodePort> Ports(ShaderGraphDefinitions definitions, GraphNodeRecord node)
                    => definitions.Describe(node);

                public static ShaderGraphInspection Inspect(ShaderDocuments documents, ShaderDocument source)
                    => documents.Inspect(source);

                public static EditorActionResult EditShader(IEditorActions actions, ShaderDocuments documents, ShaderDocument source)
                {
                    ShaderGraphSnapshot snapshot = documents.Read(source);
                    var edit = new ShaderGraphEdit
                    {
                        assignment = documents.CaptureAssignment(source, snapshot.document, snapshot.token),
                        name = "Edit Shader source"
                    };
                    return actions.Execute(actions.CreateRequest(ShaderActionIDs.EDIT_DRAFT, edit));
                }
                public static SerializedRenderExtensionState Capture<T>(T settings) where T : class, ISerializable
                    => new(EditorAssets.CaptureProperties(settings));

                public static (string contentHash, bool imported) SaveSource(AssetPath path)
                {
                    AssetSourceSnapshot snapshot = EditorAssets.ReadNativeSource(path);
                    return EditorAssets.SaveNativeSource(path, snapshot.bytes, snapshot.contentHash);
                }

                public static InnoEditor.Interactions.EditorActionResult Edit<T>(
                    InnoEditor.Interactions.IEditorActions actions,
                    PipelineDocuments documents,
                    AssetPath path,
                    T settings
                ) where T : class, ISerializable
                {
                    System.Guid id = documents.Open(path);
                    System.Guid revision = documents.GetRevision(id);
                    RenderPipelineAsset candidate = documents.Read(id);
                    candidate.pipelineState = Capture(settings);
                    var edit = new AssetDraftEdit
                    {
                        entries = [documents.CaptureAssignment(id, candidate, revision)]
                    };
                    return actions.Execute(actions.CreateRequest(PipelineActionIDs.EDIT_DRAFT, edit));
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
                public override GraphDocument Expand(ShaderTargetContext context, CancellationToken cancellationToken)
                    => ShaderGraphTemplates.CreateRaster(context.serialization, context.references);
            }

            [ShaderGraphTemplate("tests.script-template", "Script Surface")]
            public sealed class ShaderTemplateProbe : ShaderGraphTemplate
            {
                public override GraphDocument Create(SerializationRegistry serialization, SerializationContext context)
                {
                    GraphDocument graph = ShaderGraphTemplates.CreateRaster(serialization, context);
                    ShaderParameterPresentation.Write(graph, new("gain"), new()
                    { group = "Surface", description = "Preview gain", hasRange = true, minimum = 0, maximum = 2 }, serialization, context);
                    ShaderGraphDocument.SetTarget(graph, "tests.script-target", serialization, context);
                    return ShaderGraphBindings.RemoveNodes(graph, [], serialization, context);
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
            using InnoEditor.Core;
            using InnoEditor.Interactions;

            public sealed class ProjectTools
            {
                public EditorContext? context { get; set; }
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
            using InnoEditor.Core;
            using InnoEditor.Interactions;

            public sealed class TestedBehaviorTests
            {
                public EditorContext? context { get; set; }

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
    public void RuntimeSourceCannotReferenceEditorApiButEditorSourceCan()
    {
        const string SOURCE = """
            using InnoEditor.Core;
            using InnoEditor.Interactions;

            public sealed class EditorApiProbe
            {
                public EditorContext? context { get; set; }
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
        XElement manager = Assert.Single(members.Where(member => member.Attribute("name")?.Value == "T:InnoEngine.Scene.SceneManager"));
        Assert.Contains("scene operations", manager.Element("summary")!.Value, StringComparison.Ordinal);
        Assert.Contains(manager.Descendants("see"), reference => reference.Attribute("cref")?.Value == "T:InnoEngine.Scene.SceneWorld");
        Assert.Contains(
            members,
            member => (
                member.Attribute("name")?.Value == "P:InnoEngine.Scene.SceneManager.activeScene"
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AssetPath InvokePublicPathProbe(string assemblyPath)
    {
        var lifetime = new AssemblyLoadContext("source-local-path-test", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(File.ReadAllBytes(assemblyPath));
            Assembly assembly = lifetime.LoadFromStream(stream);
            Func<AssetPath> resolve = assembly.GetType("SourceLocalPathProbe", throwOnError: true)!.GetMethod(
                "Resolve",
                BindingFlags.Public | BindingFlags.Static
            )!.CreateDelegate<Func<AssetPath>>();
            return resolve();
        }
        finally
        {
            lifetime.Unload();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyInstalledScenePlugin(ScriptingFixture fixture)
    {
        using RuntimeSession session = fixture.host.CreateSession(new RuntimeSessionOptions { kind = RuntimeSessionKind.Play });
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = SceneManager.LoadNewScene("Plugin scene");
        GameObject owner = scene.CreateObject("Plugin owner");
        GameComponent component = owner.AddComponent(fixture.ResolveActiveType("FixtureSceneComponent"));
        GameSystem system = scene.AddSystem(fixture.ResolveActiveType("FixtureSceneSystem"));
        session.Tick(0.016f);
        Assert.Same(system, SceneManager.FindCommitted<GameSystem>(system.identity.persistentID));
        SerializedProperty value = Assert.Single(fixture.host.serialization.GetProperties(component), property => property.name == "value");
        Assert.Equal(1, Assert.IsType<int>(value.GetValue()));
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
