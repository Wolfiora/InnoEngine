using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Integration.MacOSArm64.Bgfx;
using Inno.Rendering.Runtime;
using Inno.Rendering.Shaders;
using Inno.Testing.Content;

namespace Inno.Rendering.Assets.Authoring.Tests;

[Collection("Rendering assets serialization")]
public sealed class RenderingImporterIntegrationTests : IDisposable
{
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphArtifact m_shaderGraphArtifact = new();
    private readonly ShaderSourceBundle m_shaderSourceBundle = new();

    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly string m_root;
    private readonly string m_assets;
    private readonly string m_library;
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly DiagnosticHub m_diagnostics = new();
    private readonly LogRouter m_logs = new();

    public RenderingImporterIntegrationTests()
    {
        m_root = Path.Combine(Path.GetTempPath(), "InnoRenderingImporterTests", Guid.NewGuid().ToString("N"));
        m_assets = Path.Combine(m_root, "Assets");
        m_library = Path.Combine(m_root, "Library");
        Directory.CreateDirectory(m_assets);
        m_identityScope = m_identities.EnterScope();
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(RenderingImporterIntegrationTests).Assembly)
        });
        _ = typeof(AssetSerializationServices);
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        var profiles = new MacOSArm64BgfxShaderProfiles();
        _ = new BgfxShadercToolchain(profiles.target);
        m_types.Rebuild();
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_identityScope.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public void LoaderUsesGraphShaderMaterialAndPipelineAssetsWithOneCompilationModel()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, m_serialization, SerializationContext.empty);
        definition.name = "Tests/Basic";
        definition.properties =
        [
            .. definition.properties,
            new ShaderPropertyDefinition(
                new ShaderPropertyID("roughness"),
                "Roughness",
                ShaderPropertyType.Float,
                ShaderStage.Fragment,
                MaterialValue.FromFloat(0.5f)
            )
        ];
        definition.techniques = [new ShaderTechniqueDefinition(
            new ShaderTechniqueID("default"),
            new ShaderContractID("tests.surface"),
            [new ShaderTechniquePass(new ShaderPassRoleID("draw"), "Main")]
        )];
        graph.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(m_serialization.Serialize(definition), m_serialization, SerializationContext.empty)
        );
        WriteBytes("Shaders/basic.ishader", m_graphCodec.Encode(graph, m_serialization));
        WriteText("Meshes/triangle.obj", "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        var png = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(png, 0);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), 8);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20, 4), 4);
        WriteBytes("Textures/color.png", png);

        using (AssetLoader writer = CreateLoader(m_assets, m_library))
        {
            ShaderAsset shader = Assert.IsType<ShaderAsset>(writer.Load(AssetPath.Project("Shaders/basic.ishader"), typeof(ShaderAsset)));

            var material = new MaterialAsset { shader = shader };
            material.Set(new ShaderPropertyID("roughness"), MaterialValue.FromFloat(0.25f));
            material.SetMetadata("tests.queue", "opaque");
            Assert.True(writer.Save(AssetPath.Project("Materials/basic.imaterial"), material));

            var pipeline = new RenderPipelineAsset
            {
                pipelineTypeId = "tests.pipeline",
                pipelineState = new SerializedRenderExtensionState(Guid.Empty, [1, 2, 3])
            };
            pipeline.SetFeatures([new RenderFeatureConfiguration("tests.outline")]);
            Assert.True(writer.Save(AssetPath.Project("Pipelines/default.irenderpipeline"), pipeline));
        }

        using AssetLoader loader = CreateLoader(m_assets, m_library);
        ShaderAsset loadedShader = Assert.IsType<ShaderAsset>(
            loader.Load(AssetPath.Project("Shaders/basic.ishader"), typeof(ShaderAsset))
        );
        MaterialAsset loadedMaterial = Assert.IsType<MaterialAsset>(
            loader.Load(AssetPath.Project("Materials/basic.imaterial"), typeof(MaterialAsset))
        );
        RenderPipelineAsset loadedPipeline = Assert.IsType<RenderPipelineAsset>(
            loader.Load(AssetPath.Project("Pipelines/default.irenderpipeline"), typeof(RenderPipelineAsset))
        );
        GeometryAsset geometry = Assert.IsType<GeometryAsset>(
            loader.Load(AssetPath.Project("Meshes/triangle.obj"), typeof(GeometryAsset))
        );
        TextureAsset texture = Assert.IsType<TextureAsset>(
            loader.Load(AssetPath.Project("Textures/color.png"), typeof(TextureAsset))
        );

        Assert.Equal("Tests/Basic", loadedShader.definition!.name);
        Assert.True(loadedShader.runtimePayload.IsEmpty);
        Assert.Equal(
            graph.nodes.Count,
            m_shaderGraphArtifact.ReadDocument(m_shaderGraphArtifact.Read(loadedShader, loader), m_serialization).nodes.Count
        );
        Assert.Same(loadedShader, loadedMaterial.shader);
        Assert.True(loadedMaterial.TryGet(new ShaderPropertyID("roughness"), out MaterialValue roughness));
        Assert.Equal(0.25f, roughness.vector.x);
        Assert.True(loadedMaterial.TryGetMetadata("tests.queue", out string? queue));
        Assert.Equal("opaque", queue);
        Assert.Equal("tests.pipeline", loadedPipeline.pipelineTypeId);
        Assert.Equal([1, 2, 3], loadedPipeline.pipelineState.propertyData);
        Assert.Single(loadedPipeline.features);
        Assert.Equal(3, geometry.vertexCount);
        Assert.Equal(8, texture.width);
        Assert.Equal(TextureColorSpace.Srgb, texture.colorSpace);
    }

    [Fact]
    public void LoaderIndexesBlankMaterialsAndPipelinesAsUnassigned()
    {
        AssetPath materialPath = AssetPath.Project("Material.imaterial");
        AssetPath pipelinePath = AssetPath.Project("Pipeline.irenderpipeline");
        using (AssetLoader writer = CreateLoader(m_assets, m_library))
        {
            Assert.True(writer.Save(materialPath, new MaterialAsset()));
            Assert.True(writer.Save(pipelinePath, new RenderPipelineAsset()));
        }

        using AssetLoader loader = CreateLoader(m_assets, m_library);
        MaterialAsset material = Assert.IsType<MaterialAsset>(loader.Load(materialPath, typeof(MaterialAsset)));
        RenderPipelineAsset pipeline = Assert.IsType<RenderPipelineAsset>(loader.Load(pipelinePath, typeof(RenderPipelineAsset)));
        Assert.Null(material.shader);
        Assert.Empty(pipeline.pipelineTypeId);
        Assert.Empty(pipeline.features);
    }

    [Fact]
    public void ShaderIncludesUseTheCandidateMountSnapshotAndDeclaredPluginDependencies()
    {
        var providerID = new AssetSourceID("tests.provider");
        var consumerID = new AssetSourceID("tests.consumer");
        string providerRoot = Path.Combine(m_root, "ProviderPlugin");
        string consumerRoot = Path.Combine(m_root, "ConsumerPlugin");
        Directory.CreateDirectory(providerRoot);
        Directory.CreateDirectory(consumerRoot);
        WriteReadOnlyShaderSource(
            providerRoot,
            "common.ishadersource",
            "vec4 ProviderColor() { return vec4(0.2, 0.4, 0.6, 1.0); }",
            "ProviderColor"
        );
        WriteReadOnlyShaderSource(
            consumerRoot,
            "local.ishadersource",
            "float LocalValue() { return 0.5; }",
            "LocalValue"
        );
        WriteReadOnlyShaderSource(
            consumerRoot,
            "main.ishadersource",
            """
            #include "local.ishadersource"
            #include "tests.provider::common.ishadersource"
            vec4 Evaluate() { return ProviderColor() * LocalValue(); }
            """
        );
        var project = new AssetSourceMount(AssetSourceID.project, m_assets, isReadOnly: false);
        var provider = new AssetSourceMount(providerID, providerRoot, isReadOnly: true);
        var undeclaredConsumer = new AssetSourceMount(consumerID, consumerRoot, isReadOnly: true);

        using (AssetLoader undeclared = CreateLoader(
            [project, provider, undeclaredConsumer],
            Path.Combine(m_root, "UndeclaredLibrary")
        )) {
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => undeclared.Rescan());
            Assert.Contains("did not declare dependency", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        var declaredConsumer = new AssetSourceMount(consumerID, consumerRoot, isReadOnly: true, dependencies: [providerID]);
        using AssetLoader loader = CreateLoader([project, provider, declaredConsumer], Path.Combine(m_root, "DeclaredLibrary"));
        loader.Rescan();
        ShaderFunctionAsset shader = Assert.IsType<ShaderFunctionAsset>(
            loader.Load(new AssetPath(consumerID, "main.ishadersource"), typeof(ShaderFunctionAsset))
        );
        ShaderSourceImplementationRequest request = Assert.Single(
            m_shaderSourceBundle.Decode(m_shaderSourceBundle.Read(shader, loader), "Evaluate", m_serialization)
        );
        using var frontends = new ShaderSourceFrontendRegistry(m_types);
        ShaderSourceModuleAnalysis analysis = frontends.AnalyzeModule([request]);
        Assert.True(analysis.succeeded, string.Join("\n", analysis.diagnostics.Select(static value => value.message)));
        Assert.Equal("Evaluate", Assert.Single(shader.exports));
        Assert.Equal(3, Assert.Single(analysis.implementations).sources.Count);
        Assert.Equal(
            [
                new AssetPath(consumerID, "local.ishadersource"),
                new AssetPath(providerID, "common.ishadersource")
            ],
            loader.GetImportDependencies(shader)
        );
    }

    [Fact]
    public void RuntimeExportStripsGraphAndFunctionArtifactsAndPreservesShaderIdentityAndDefinition()
    {
        WriteBytes(
            "Surface.ishader",
            m_graphCodec.Encode(m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty), m_serialization)
        );
        WriteReadOnlyShaderSource(m_assets, "Function.ishadersource", "vec4 Evaluate(vec4 color) { return color; }");
        using AssetLoader loader = CreateLoader(m_assets, m_library);
        ShaderAsset shader = Assert.IsType<ShaderAsset>(loader.Load(AssetPath.Project("Surface.ishader"), typeof(ShaderAsset)));
        ShaderFunctionAsset function = Assert.IsType<ShaderFunctionAsset>(
            loader.Load(AssetPath.Project("Function.ishadersource"), typeof(ShaderFunctionAsset))
        );
        Assert.NotEmpty(m_shaderGraphArtifact.Read(shader, loader));
        Assert.NotEmpty(m_shaderSourceBundle.Read(function, loader));
        string destination = Path.Combine(m_root, "PlayerContent");
        AssetRuntimeContentInfo content = loader.ExportRuntimeArtifacts(destination);
        Assert.Equal(1, content.assetCount);
        using SerializationGeneration generation = m_serialization.CaptureGeneration();
        using ContentTestStore contentStore = ContentTestStore.FromDirectory(destination);
        using var runtime = new AssetDatabase(contentStore, generation, m_types.current, new IdentityAllocator());
        ShaderAsset deployed = runtime.Load<ShaderAsset>(shader.identity.persistentID);
        Assert.Equal(shader.identity.persistentID, deployed.identity.persistentID);
        Assert.Equal(shader.definition!.name, deployed.definition!.name);
        Assert.True(deployed.runtimePayload.IsEmpty);
        Assert.False(runtime.TryGetArtifact(shader.identity.persistentID, ShaderGraphArtifact.OUTPUT_NAME, out _));
        Assert.False(runtime.TryGetArtifact(function.identity.persistentID, ShaderSourceBundle.OUTPUT_NAME, out _));
        foreach (string file in Directory.EnumerateFiles(Path.Combine(destination, "Artifacts"), "*", SearchOption.AllDirectories))
        {
            string bytes = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("inno.shader.stage-input", bytes);
            Assert.DoesNotContain("vec4 Evaluate", bytes);
        }
    }

    [Fact]
    public void OneShaderSourceLibraryExportsMultipleExplicitGraphFunctions()
    {
        WriteReadOnlyShaderSource(
            m_assets,
            "Library.ishadersource",
            "float Exposure(float value) { return value; }\nvec4 Tint(vec4 color) { return color; }",
            "Exposure",
            "Tint"
        );
        using AssetLoader loader = CreateLoader(m_assets, m_library);
        ShaderFunctionAsset library = Assert.IsType<ShaderFunctionAsset>(
            loader.Load(AssetPath.Project("Library.ishadersource"), typeof(ShaderFunctionAsset))
        );
        Assert.Equal(new[] { "Exposure", "Tint" }, library.exports);
        byte[] bundle = m_shaderSourceBundle.Read(library, loader);
        using var frontends = new ShaderSourceFrontendRegistry(m_types);
        Assert.Equal(
            "Exposure",
            Assert.Single(
                frontends.AnalyzeModule(m_shaderSourceBundle.Decode(bundle, "Exposure", m_serialization)).implementations
            ).entryPoint
        );
        Assert.Equal(
            "Tint",
            Assert.Single(
                frontends.AnalyzeModule(m_shaderSourceBundle.Decode(bundle, "Tint", m_serialization)).implementations
            ).entryPoint
        );
        Assert.Throws<InvalidOperationException>(() => m_shaderSourceBundle.Decode(bundle, "PrivateHelper", m_serialization));
    }

    [Fact]
    public void InvalidGraphAutosaveSurvivesImportFailureAndRestartWithoutLosingMissingRecords()
    {
        AssetPath path = AssetPath.Project("unfinished.ishader");
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        graph.AddNode(new GraphNodeRecord(new GraphNodeID("missing"), "unavailable.shader-node"));
        graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID("unresolved"),
                new GraphEndpoint(new GraphNodeID("missing"), new GraphPortID("old-output")),
                new GraphEndpoint(new GraphNodeID("fragment"), new GraphPortID("old-input"))
            )
        );
        byte[] expected = m_graphCodec.Encode(graph, m_serialization);
        using (AssetPipeline pipeline = CreatePipeline())
        {
            var store = new ShaderGraphSourceStore(pipeline, m_serialization);
            _ = store.Save(path, graph, null);
            Assert.Equal(expected, m_graphCodec.Encode(store.Read(path).document, m_serialization));
        }
        using AssetPipeline restarted = CreatePipeline();
        var reopened = new ShaderGraphSourceStore(restarted, m_serialization);
        Assert.Equal(expected, m_graphCodec.Encode(reopened.Read(path).document, m_serialization));
    }

    [Fact]
    public void ShaderSaveRejectsExternalEditsDeletionAndNewFileCollisions()
    {
        using AssetPipeline pipeline = CreatePipeline();
        var store = new ShaderGraphSourceStore(pipeline, m_serialization);
        AssetPath path = AssetPath.Project("conflict.ishader");
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        string hash = store.Save(path, graph, null);
        Assert.Throws<IOException>(() => store.Save(path, graph, null));
        GraphDocument external = graph.Clone();
        external.nodes[0].position = new(111, 222);
        byte[] bytes = m_graphCodec.Encode(external, m_serialization);
        WriteBytes(path.localPath, bytes);
        Assert.Throws<IOException>(() => store.Save(path, graph, hash));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(m_assets, path.localPath)));
        File.Delete(Path.Combine(m_assets, path.localPath));
        Assert.Throws<IOException>(() => store.Save(path, graph, hash));
    }

    [Fact]
    public void ReadOnlyInstalledGraphCanBeReadButNeverAutosaved()
    {
        string installed = Path.Combine(m_root, "Installed");
        Directory.CreateDirectory(installed);
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        byte[] bytes = m_graphCodec.Encode(graph, m_serialization);
        File.WriteAllBytes(Path.Combine(installed, "shader.ishader"), bytes);
        File.WriteAllBytes(
            Path.Combine(installed, "shader.ishader.imeta"),
            m_serialization.Serialize(new RenderingAssetSourceMeta
            {
                persistentId = Guid.NewGuid(),
                sourceKind = (int)AssetSourceKind.File,
                importerId = "inno.rendering.shader"
            })
        );
        var id = new AssetSourceID("test.installed");
        using AssetPipeline pipeline = CreatePipeline(
            [new AssetSourceMount(AssetSourceID.project, m_assets, false), new AssetSourceMount(id, installed, true)]
        );
        var store = new ShaderGraphSourceStore(pipeline, m_serialization);
        var path = new AssetPath(id, "shader.ishader");
        ShaderGraphSourceSnapshot snapshot = store.Read(path);
        Assert.True(snapshot.isReadOnly);
        Assert.Throws<InvalidOperationException>(() => store.Save(path, graph, snapshot.contentHash));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(installed, "shader.ishader")));
    }

    [Fact]
    public void NativePipelineSettingsCaptureNestedReferencesAndRestoreAgainstTheirOwner()
    {
        GraphDocument graph = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        WriteBytes("surface.ishader", m_graphCodec.Encode(graph, m_serialization));
        using AssetPipeline assets = CreatePipeline();
        ShaderAsset shader = assets.Load<ShaderAsset>(AssetPath.Project("surface.ishader"));
        var state = new SerializedRenderExtensionState(
            assets.CaptureProperties(new NestedPipelineSettings
            {
                nested = new NestedPipelineReferences { shader = shader }
            })
        );
        Assert.Equal(shader.identity.persistentID, Assert.Single(state.dependencies).persistentID);
        var pipeline = new RenderPipelineAsset { pipelineTypeId = "tests.pipeline", pipelineState = state };
        AssetPath path = AssetPath.Project("configured.irenderpipeline");
        Assert.True(assets.Save(path, pipeline));
        RenderPipelineAsset loaded = assets.Load<RenderPipelineAsset>(path);
        var context = new RenderExtensionStateContext(loaded);
        Assert.Equal(shader.identity.persistentID, Assert.Single(assets.GetDependencies(loaded)).persistentID);
        var restored = new NestedPipelineSettings();
        context.Restore(loaded.pipelineState, restored);
        Assert.Same(shader, restored.nested.shader);
        var ownedContext = new RenderExtensionStateContext(loaded);
        var restoredThroughOwner = new NestedPipelineSettings();
        ownedContext.Restore(loaded.pipelineState, restoredThroughOwner);
        Assert.Same(shader, restoredThroughOwner.nested.shader);
        Assert.Throws<InvalidOperationException>(
            () => new RenderPipelineAsset().RestoreProperties(state.stableTypeId, state.propertyData, new NestedPipelineSettings())
        );
        Assert.Throws<InvalidOperationException>(() => context.Restore(loaded.pipelineState, new OtherPipelineSettings()));
        using var other = new AssetLoader(
            m_types,
            m_serialization,
            new IdentityAllocator(),
            m_diagnostics,
            m_logs,
            m_assets,
            Path.Combine(m_root, "IsolatedLibrary")
        );
        RenderPipelineAsset otherPipeline = Assert.IsType<RenderPipelineAsset>(other.Load(path, typeof(RenderPipelineAsset)));
        ShaderAsset otherShader = Assert.IsType<ShaderAsset>(other.Load(AssetPath.Project("surface.ishader"), typeof(ShaderAsset)));
        Assert.Equal(shader.identity.persistentID, otherShader.identity.persistentID);
        Assert.NotSame(shader, otherShader);
        var second = new NestedPipelineSettings();
        new RenderExtensionStateContext(otherPipeline).Restore(otherPipeline.pipelineState, second);
        Assert.Same(otherShader, second.nested.shader);
        var firstAgain = new NestedPipelineSettings();
        ownedContext.Restore(loaded.pipelineState, firstAgain);
        Assert.Same(shader, firstAgain.nested.shader);
    }

    private AssetLoader CreateLoader(
        string assetRoot,
        string libraryRoot
    ) => new(m_types, m_serialization, m_identities, m_diagnostics, m_logs, assetRoot, libraryRoot);

    private AssetLoader CreateLoader(
        IReadOnlyList<AssetSourceMount> mounts,
        string libraryRoot
    ) => new(m_types, m_serialization, m_identities, m_diagnostics, m_logs, mounts, libraryRoot);

    private AssetPipeline CreatePipeline(IReadOnlyList<AssetSourceMount>? mounts = null)
        => new(
            m_modules,
            m_types,
            m_serialization,
            m_identities,
            m_diagnostics,
            m_logs,
            new AssetPipelineOptions
            {
                assetRoot = m_assets,
                libraryRoot = m_library,
                enableFileSystemWatcher = false,
                sourceMounts = mounts
            }
        );

    private void WriteText(
        string relativePath,
        string value
    ) => WriteBytes(relativePath, Encoding.UTF8.GetBytes(value));

    private void WriteBytes(
        string relativePath,
        byte[] bytes
    ) {
        string path = Path.Combine(m_assets, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private void WriteReadOnlyShaderSource(
        string root,
        string localPath,
        string content,
        params string[] exports
    ) {
        if (exports.Length == 0) exports = ["Evaluate"];
        string path = Path.Combine(root, localPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, Encoding.UTF8);
        File.WriteAllBytes(
            path + ".imeta",
            m_serialization.Serialize(
                new RenderingAssetSourceMeta
                {
                    persistentId = Guid.NewGuid(),
                    sourceKind = (int)AssetSourceKind.File,
                    importerId = "inno.rendering.shader-function",
                    importerSettingsBytes = m_serialization.Serialize(new RenderingImportSettingsEnvelope
                    {
                        stableTypeId = Guid.Parse("59c92a59-ef51-4587-b917-df5d187d2717"),
                        properties = m_serialization.Encode(writer => writer.WriteProperties(new ShaderSourceImportSettings
                        {
                            languageId = "inno.shader-language.bgfx-sc",
                            implementationId = "bgfx",
                            exports = exports
                        }))
                    })
                }
            )
        );
    }

    [StableTypeID("5c438963-794a-4fde-bd59-45c00d7479de")]
    private sealed class NestedPipelineSettings : ISerializable
    {
        [SerializableProperty]
        public NestedPipelineReferences nested { get; set; }
    }

    private struct NestedPipelineReferences
    {
        public ShaderAsset? shader { get; set; }
    }

    [StableTypeID("830a7851-bc19-44d4-a6e6-a6c38f6bb972")]
    private sealed class OtherPipelineSettings : ISerializable;
}
