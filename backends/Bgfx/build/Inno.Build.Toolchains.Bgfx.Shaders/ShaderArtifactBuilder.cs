using System;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Diagnostics;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;

namespace Inno.Build.Toolchains.Bgfx.Shaders;

/// <summary>
/// Compiles authored shader graphs through the standard import, IR and artifact pipeline.
/// </summary>
public sealed class ShaderArtifactBuilder
{
    private readonly ShaderBuildInputs m_inputs;

    /// <summary>
    /// Creates a builder bound to one operation's captured shader source and permanent import metadata.
    /// </summary>
    /// <param name="inputs">
    /// The source snapshot to materialize and verify before publishing each artifact.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The input snapshot is null.
    /// </exception>
    public ShaderArtifactBuilder(ShaderBuildInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        m_inputs = inputs;
    }

    /// <summary>
    /// Imports and compiles one shader graph for an explicitly selected graphics target.
    /// </summary>
    /// <param name="workspace">
    /// A fresh caller-owned operation directory retained until compilation returns. The caller releases it after all consumers finish.
    /// </param>
    /// <param name="shaderPath">
    /// The source-local shader graph path.
    /// </param>
    /// <param name="platform">
    /// The native compiler's target platform.
    /// </param>
    /// <param name="backend">
    /// The graphics API for the compiled artifact.
    /// </param>
    /// <param name="outputFile">
    /// The artifact destination, replaced atomically after successful compilation.
    /// </param>
    /// <param name="tools">
    /// The host-selected executable distribution, or null for the application's deployed tools.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels import and native compilation before replacing the destination artifact.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// Import or shader compilation fails.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A required shader path or output path is blank.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The workspace is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The borrowed workspace has been released or is not empty.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Import, copying, verification or compilation was canceled before publication.
    /// </exception>
    public void Compile(
        ProcessOwnedDirectory workspace,
        string shaderPath,
        BgfxShaderTargetProfile platform,
        GraphicsApi backend,
        string outputFile,
        ToolRunner? tools = null,
        CancellationToken cancellationToken = default
    ) {
        var renderShaderArtifactCodec = new RenderShaderArtifactCodec();

        var atomicFile = new AtomicFile();
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFile);
        RenderShaderArtifact artifact = CompileArtifact(workspace, shaderPath, platform, backend, tools, cancellationToken);
        byte[] payload = renderShaderArtifactCodec.Encode(artifact);
        m_inputs.VerifyUnchanged(cancellationToken);
        atomicFile.WriteAllBytes(Path.GetFullPath(outputFile), payload);
    }

    /// <summary>
    /// Compiles one raster graph into device-only program facts for an embedded adapter distribution.
    /// </summary>
    /// <param name="workspace">
    /// A fresh caller-owned operation directory retained until compilation returns. The caller releases it after all consumers finish.
    /// </param>
    /// <param name="shaderPath">
    /// The source-local graph whose sole raster pass becomes the device program.
    /// </param>
    /// <param name="platform">
    /// The compiler's native target platform.
    /// </param>
    /// <param name="backend">
    /// The graphics API for the program binaries.
    /// </param>
    /// <param name="outputFile">
    /// The device artifact destination, atomically replaced after successful compilation.
    /// </param>
    /// <param name="tools">
    /// The host-selected executable distribution, or null for the application's deployed tools.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels import and native compilation before replacing the destination artifact.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A required shader path or output path is blank.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Compilation fails or the graph does not define exactly one raster program.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The workspace is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The borrowed workspace has been released or is not empty.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Import, copying, verification or compilation was canceled before publication.
    /// </exception>
    public void CompileGraphicsProgram(
        ProcessOwnedDirectory workspace,
        string shaderPath,
        BgfxShaderTargetProfile platform,
        GraphicsApi backend,
        string outputFile,
        ToolRunner? tools = null,
        CancellationToken cancellationToken = default
    ) {
        var atomicFile = new AtomicFile();
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFile);
        RenderShaderArtifact artifact = CompileArtifact(workspace, shaderPath, platform, backend, tools, cancellationToken);
        if (artifact.passes.Count != 1 || artifact.passes[0].programKind != ShaderProgramKind.Raster)
        {
            throw new InvalidDataException("A device graphics program requires exactly one raster pass.");
        }
        RenderShaderPassArtifact pass = artifact.passes[0];
        RenderShaderBindingDescriptor[] bindings = pass.shaderInterface.bindings.Select(static binding => new RenderShaderBindingDescriptor(
            new RenderBindingID(binding.id.value),
            binding.bindingKind switch
            {
                ShaderPropertyBindingKind.Uniform => RenderShaderBindingKind.Uniform,
                ShaderPropertyBindingKind.SampledTexture => RenderShaderBindingKind.Texture,
                ShaderPropertyBindingKind.StorageTexture => RenderShaderBindingKind.StorageTexture,
                ShaderPropertyBindingKind.StorageBuffer => RenderShaderBindingKind.StorageBuffer,
                _ => throw new InvalidDataException("A device program contains an unsupported binding domain.")
            },
            slot: binding.location ?? 0,
            uniformType: binding.type == ShaderPropertyType.Matrix4x4 ? RenderUniformType.Matrix4x4 : RenderUniformType.Vector4,
            count: binding.arrayCount,
            storageAccess: binding.storageAccess,
            nativeName: binding.nativeName
        )).ToArray();
        var descriptor = new GraphicsPipelineDescriptor(
            pass.stages.Single(static stage => stage.stage == ShaderStage.Vertex).bytes.Span,
            pass.stages.Single(static stage => stage.stage == ShaderStage.Fragment).bytes.Span,
            bindings,
            null,
            pass.rasterState
        );
        byte[] payload = new GraphicsProgramArtifactCodec().Encode(descriptor);
        m_inputs.VerifyUnchanged(cancellationToken);
        atomicFile.WriteAllBytes(Path.GetFullPath(outputFile), payload);
    }

    private RenderShaderArtifact CompileArtifact(
        ProcessOwnedDirectory workspace,
        string shaderPath,
        BgfxShaderTargetProfile platform,
        GraphicsApi backend,
        ToolRunner? tools,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(shaderPath);
        string scratch = workspace.directory;
        if (!Directory.Exists(scratch) || Directory.EnumerateFileSystemEntries(scratch).Any())
        {
            throw new InvalidOperationException("Shader compilation requires a fresh, retained operation directory.");
        }
        string assetRoot = m_inputs.Materialize(scratch, cancellationToken);
        var identities = new IdentityAllocator();
        using IDisposable identityScope = identities.EnterScope();
        var diagnostics = new DiagnosticHub();
        using IDisposable diagnosticScope = diagnostics.EnterScope();
        diagnostics.RegisterSink(new DiagnosticOutput());
        using var logs = new LogRouter();
        using var modules = new ModuleHost(
            new ModuleHostOptions() { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderArtifactBuilder).Assembly)}
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        using var serialization = new SerializationRegistry(types, new ReflectionSerializationMetadataSource());
        using var assets = new AssetPipeline(
            modules,
            types,
            serialization,
            identities,
            diagnostics,
            logs,
            new AssetPipelineOptions() { assetRoot = Path.GetFullPath(assetRoot), libraryRoot = Path.Combine(scratch, "Library") }
        );
        var path = new AssetPath(new AssetSourceID(), shaderPath);
        // A fresh source import must succeed. An earlier build artifact never masks current source errors.
        if (!assets.Import(path))
        {
            throw new InvalidDataException($"Shader source '{path}' failed to import.");
        }
        ShaderAsset shader = assets.Load<ShaderAsset>(path);
        GraphicsCapabilities capabilities = platform.Resolve(backend).capabilities;
        var compiler = new ShaderCompiler(new BgfxShadercToolchain(platform, tools));
        ShaderCompileTarget target = compiler.CreateTarget(capabilities);
        ShaderCompilationResult result = compiler.CompileGraphAsync(
            shader,
            target,
            new RenderShaderVariant(),
            types,
            serialization,
            new AssetSerializationContext().Create(assets),
            assets,
            cancellationToken
        ).AsTask().GetAwaiter().GetResult();
        foreach (ShaderDiagnostic diagnostic in result.diagnostics)
        {
            Console.Error.WriteLine($"{diagnostic.code}: {diagnostic.message}");
        }
        if (!result.succeeded || result.artifact is null)
        {
            throw new InvalidDataException("Shader compilation failed; the output was not replaced.");
        }
        Console.WriteLine($"Compiled {path}: {result.artifact.passes.Count} passes, {target.key}");
        m_inputs.VerifyUnchanged(cancellationToken);
        return result.artifact.CreateRuntimeArtifact();
    }

    private sealed class DiagnosticOutput : IDiagnosticSink
    {
        /// <summary>
        /// Records errors from the current diagnostic report.
        /// </summary>
        /// <param name="report">
        /// The report consumed by replace; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        public void Replace(DiagnosticReport report)
        {
            foreach (Diagnostic diagnostic in report.diagnostics)
            {
                if (diagnostic.severity == DiagnosticSeverity.Error)
                {
                    Console.Error.WriteLine($"{diagnostic.code}: {diagnostic.message}");
                }
            }
        }

        /// <summary>
        /// Ignores report removal because console output retains no diagnostic state.
        /// </summary>
        /// <param name="source">
        /// The diagnostic source whose report was removed.
        /// </param>
        public void Clear(DiagnosticSource source) {}
    }
}
