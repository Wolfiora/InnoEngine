using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

using EngineVector4 = Inno.Core.Mathematics.Vector4;

namespace Inno.Editor.Shaders.Tests;

public abstract class ShaderEditorFixture : IDisposable
{
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly GraphDocumentCodec m_graphCodec = new();
    protected readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoShaderEditorWorkflow", Guid.NewGuid().ToString("N"));
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly ModuleHost m_modules;
    protected readonly TypeCatalog m_types;
    protected readonly SerializationRegistry m_serialization;
    protected readonly LogRouter m_logs = new();
    protected readonly WorkflowLogs m_messages = new();
    private readonly DiagnosticHub m_diagnostics;
    private readonly IDisposable m_diagnosticScope;
    private readonly DiagnosticReporter m_reporter;
    protected readonly AssetPipeline m_assets;
    protected readonly EditorRenderTargetArtifactProvider m_artifacts;
    protected readonly WorkflowSink m_sink = new();
    protected readonly ShaderGraphSourceStore m_source;
    protected EditorInteractionRuntime m_runtime;

    protected ShaderEditorFixture()
    {
        Directory.CreateDirectory(Path.Combine(m_root, "Assets"));
        m_logs.RegisterSink(m_messages);
        m_identityScope = m_identities.EnterScope();
        _ = typeof(ShaderGraphSourceStore);
        _ = typeof(GraphEditorModule);
        m_modules = new(
            new ModuleHostOptions() { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderEditorFixture).Assembly) }
        );
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
        m_diagnostics = new DiagnosticHub();
        m_diagnosticScope = m_diagnostics.EnterScope();
        m_reporter = m_diagnostics.CreateReporter(new DiagnosticSource("tests.shader-editor", "Shader Editor workflow"));
        m_assets = new(
            m_modules,
            m_types,
            m_serialization,
            m_identities,
            m_diagnostics,
            m_logs,
            AssetPipelineOptions.Create(
                Path.Combine(m_root, "Assets"),
                Path.Combine(m_root, "Library")
            )with { enableFileSystemWatcher = false }
        );
        m_source = new(m_assets, m_serialization);
        m_artifacts = new(
            m_assets,
            m_serialization,
            m_types,
            new ShaderCompiler(new WorkflowCompiler()),
            new BgfxTextureTargetCompiler(),
            m_reporter
        );
        m_runtime = CreateRuntime();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_artifacts.Dispose();
        m_assets.Dispose();
        m_reporter.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_diagnosticScope.Dispose();
        m_identityScope.Dispose();
        Directory.Delete(m_root, true);
    }

    protected AssetPath CreateFunction(params string[] exports)
    {
        if (exports.Length == 0)
        {
            exports = ["Evaluate"];
        }
        AssetPath path = AssetPath.Project("Function.ishadersource");
        File.WriteAllText(
            Path.Combine(m_root, "Assets", path.localPath),
            string.Join("\n", exports.Select(static function => $"float {function}(float input) {{ return input; }}"))
        );
        _ = m_assets.Import(path);
        var settings = new ShaderSourceImportSettings
        {
            languageId = "inno.shader-language.bgfx-sc",
            implementationId = "bgfx",
            exports = exports
        };
        Assert.True(m_assets.SaveImportSettings(path, settings, m_assets.GetImportSettings(path).fingerprint));
        return path;
    }

    protected AssetFileEntry Create(string name)
    {
        File.WriteAllBytes(
            Path.Combine(m_root, "Assets", name),
            m_graphCodec.Encode(
                m_shaderGraphTemplates.CreateRaster(m_serialization, m_assetSerializationContext.Create(m_assets)),
                m_serialization
            )
        );
        Assert.True(m_assets.Import(AssetPath.Project(name)));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project(name), out AssetFileEntry entry));
        return entry;
    }

    protected EditorInteractionRuntime CreateRuntime()
    {
        RenderTextureFormat[] formats = Enum.GetValues<RenderTextureFormat>();
        var capabilities = new GraphicsCapabilities(
            GraphicsApi.metal,
            GraphicsCapability.None,
            new GraphicsLimits(256, 8, 8192, 16),
            formats,
            formats,
            formats,
            formats,
            false,
            false
        );
        var runtime = new EditorInteractionRuntime(
            new EditorContext(m_root, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_types,
            m_logs,
            [
                m_types,
                m_serialization,
                m_identities,
                m_assets,
                m_sink,
                new EditorReloadCoordinator(),
                new Inno.Editor.Graph.GraphDocumentStore(),
                new EditorShaderCompilation(m_artifacts, capabilities),
                new EmptyPreviews()
            ],
            builtIns: [
                EditorModuleRegistration.Create(static () => new WorkflowProbe()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Assets.AssetImportSettingsEdits()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Graph.GraphEditorModule()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Rendering.PipelineDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.MaterialDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderGraphDefinitions()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderPreviewProviders()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderDocuments()),
                EditorModuleRegistration.Create(static () => new Inno.Editor.Shaders.ShaderFunctionDocuments())
            ]
        );
        runtime.Start();
        return runtime;
    }

    protected (AssetPath, ShaderPropertyID) CreateMaterial()
    {
        AssetFileEntry shaderEntry = Create("MaterialSurface.ishader");
        ShaderAsset shader = m_assets.Load<ShaderAsset>(shaderEntry.assetPath);
        AssetPath path = AssetPath.Project("Surface.imaterial");
        AssetSourceStore sources = m_assets.CreateSourceStore();
        sources.Save(path, sources.Encode(new MaterialAsset { shader = shader }), null);
        Assert.True(m_assets.Import(path));
        return (path, Assert.Single(shader.definition!.properties).id);
    }

    protected GraphDocumentController Controller(AssetFileEntry entry)
    {
        Assert.NotNull(m_sink.graphs);
        Assert.True(m_sink.graphs.TryOpenDocument(AssetID(entry), m_runtime.interactions.history, out GraphDocumentController? controller));
        return controller!;
    }

    protected Guid AssetID(AssetFileEntry entry)
    {
        Assert.True(m_assets.TryGetInfo(entry.assetPath, out AssetInfo? info));
        return info!.persistentID;
    }

    protected void SelectAndOpen(AssetFileEntry entry)
    {
        Assert.True(m_assets.TryGetFileSystemEntry(entry.assetPath, out AssetFileEntry current));
        m_runtime.interactions.SetSelection(current);
        Assert.True(m_runtime.interactions.TryGetModule(out ShaderDocuments? documents));
        _ = documents!.Open(current);
        m_runtime.Flush();
    }

    protected void Tick() => m_runtime.Update(new EditorFrame(1f / 60, 0, true));

    public sealed unsafe class WorkflowSink
    {
        public GraphEditorModule? graphs { get; set; }
        public MaterialDocuments? materials { get; set; }
        public PipelineDocuments? pipelines { get; set; }
    }

    protected sealed class WorkflowLogs : ILogSink
    {
        internal readonly ConcurrentQueue<string> messages = new();

        public void Receive(LogEntry entry) => messages.Enqueue(entry.message);
    }

    [EditorModule("tests.shader-workflow", order = 160)]
    public sealed unsafe class WorkflowProbe : EditorModule
    {
        /// <inheritdoc/>
        protected override void OnStart(EditorContext context)
        {
            GraphEditorModule graphs = context.modules.Get<GraphEditorModule>();
            MaterialDocuments materials = context.modules.Get<MaterialDocuments>();
            PipelineDocuments pipelines = context.modules.Get<PipelineDocuments>();
            WorkflowSink sink = context.services.Get<WorkflowSink>();
            sink.graphs = graphs;
            sink.materials = materials;
            sink.pipelines = pipelines;
        }
    }

    private sealed class WorkflowCompiler : IShaderCompilerToolchain
    {
        public string implementationID => "tests.workflow";
        public IReadOnlyList<string> supportedSourceLanguages => [];

        public ShaderCompileTarget CreateTarget(
            GraphicsCapabilities capabilities,
            bool optimize = true,
            bool debugInformation = false
        ) => new("tests:workflow", capabilities, optimize, debugInformation);

        public ValueTask<ShaderStageToolResult> CompileAsync(
            ShaderStageToolRequest request,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult(
            new ShaderStageToolResult(
                [1, 2, 3],
                request.stage.inputs
                    .Where(input => input.kind == ShaderIrInputKind.Uniform)
                    .Select(input => new ShaderStageBinding(input.id, "native_" + input.id, 0)),
                []
            )
        );
    }

    private sealed class EmptyPreviews : IEditorPreviewService
    {
        public uint deviceGeneration => 1;

        public bool TryRender(
            EditorViewportComposition composition,
            out EditorPreviewHandle handle
        ) {
            handle = default;
            return false;
        }

        public void ReleaseRendered(string viewportID) {}

        public bool TryGetTexture(
            TextureAsset texture,
            out EditorPreviewHandle handle
        ) {
            handle = default;
            return false;
        }

        public bool TryGetTextureArtifact(
            RenderTextureArtifactReference texture,
            int pixelWidth,
            int pixelHeight,
            out EditorPreviewHandle handle
        ) {
            handle = default;
            return false;
        }

        public void Draw(
            EditorPreviewHandle handle,
            Vector2 logicalSize
        ) => throw new InvalidOperationException("No texture was requested by this workflow.");

        public bool IsReady(EditorPreviewHandle handle) => false;

        public bool Release(EditorPreviewHandle handle) => false;

        public void ReleaseAll() {}
    }
}
