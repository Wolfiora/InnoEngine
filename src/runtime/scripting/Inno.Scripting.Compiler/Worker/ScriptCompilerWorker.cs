using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Diagnostics;
using Inno.Core.Jobs;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Hosts one project's Roslyn workspace on the private Compiler connection.
/// </summary>
/// <param name="projectDirectory">
/// The project owning generated artifacts.
/// </param>
/// <param name="createPresentation">
/// Creates the product's presentation compiler for the selected SDK host.
/// </param>
public sealed class ScriptCompilerWorker(
    string projectDirectory,
    Func<string, IScriptPresentationCompiler> createPresentation
) {
    private readonly ScriptApiCatalog m_api = new();
    private readonly ScriptProjectGenerator m_projects = new();
    private ScriptCompilerEngine m_engine = new(JobResourceManager.instance.processCapacity > 1);
    private FrameworkReferenceResolver m_framework = new();

    /// <summary>
    /// Serves authenticated requests until the owning Editor disconnects.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the worker.
    /// </param>
    /// <returns>
    /// The lifetime of the private connection.
    /// </returns>
    public Task RunAsync(CancellationToken cancellationToken = default)
        => new ScriptRoleServer(ScriptWorkerRole.Compiler, projectDirectory).RunAsync(HandleAsync, cancellationToken);

    private async Task<byte[]> HandleAsync(
        long revision,
        byte[] payload,
        CancellationToken cancellationToken
    ) {
        // The server admits one operation at a time, so these caches have no active readers here.
        GCMemoryInfo memory = GC.GetGCMemoryInfo();
        if (memory.HighMemoryLoadThresholdBytes > 0 && memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes)
        {
            m_engine = new ScriptCompilerEngine(JobResourceManager.instance.processCapacity > 1);
            m_framework = new FrameworkReferenceResolver();
        }
        ScriptCompilerRequest? request = null;
        try
        {
            request = JsonSerializer.Deserialize(payload, ScriptCompilerJsonContext.Default.ScriptCompilerRequest)
                      ?? throw new InvalidDataException($"Missing compiler request for revision {revision}.");
            return await ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException
                                          or ArgumentException
                                          or IOException
                                          or JsonException
                                          or BadImageFormatException)
        {
            // A rejected input belongs to this revision. Return its diagnostic over the live connection.
            string id = request?.manifest.deployment is null ? "INNO2014" : "INNO2012";
            var diagnostic = new ScriptDiagnostic(id, DiagnosticSeverity.Error, exception.Message, null, 0, 0);
            return EncodeResult(new ScriptCompilationResult(false, [diagnostic], null, null));
        }
    }

    private async Task<byte[]> ExecuteAsync(
        ScriptCompilerRequest request,
        CancellationToken cancellationToken
    ) {
        ScriptCompilationManifest manifest = request.manifest;
        var options = new ScriptCompilerOptions
        {
            projectRootDirectory = projectDirectory,
            compilationEnvironment = manifest,
            presentationCompiler = manifest.presentation is null ? null : createPresentation(manifest.host!)
        };
        if (request.operation == ScriptCompilerOperation.Compile)
        {
            ScriptCompilationResult result = await m_engine.CompileCapturedAsync(
                options,
                manifest,
                m_framework,
                m_api,
                request.capture,
                null,
                cancellationToken
            ).ConfigureAwait(false);
            return EncodeResult(result);
        }

        if (!manifest.sources.includesEditor || !Enum.IsDefined(request.operation))
        {
            throw new InvalidDataException("Invalid authoring project request.");
        }
        var inputs = new ScriptProjectInputs(options, manifest, m_framework, m_api, cancellationToken);
        if (request.operation == ScriptCompilerOperation.Project)
        {
            m_projects.Publish(inputs, cancellationToken);
        }
        else
        {
            ScriptApiReferenceBuilder builder = inputs.environment.builder;
            using ScriptApiReferenceSet runtime = builder.Build(
                options,
                inputs.runtimeApi,
                inputs.environment,
                cancellationToken: cancellationToken
            );
            using ScriptApiReferenceSet editor = builder.Build(
                options,
                inputs.editorApi,
                inputs.environment,
                inputs.runtimeApi,
                runtime,
                cancellationToken
            );
        }
        return [];
    }

    private byte[] EncodeResult(ScriptCompilationResult result)
    {
        var reply = new ScriptCompilerReply(
            result.success,
            result.diagnostics,
            result.outputDirectory,
            result.moduleDeployments,
            result.compiledAssemblies,
            result.reusedAssemblies,
            result.stageTimings,
            result.artifactFingerprints
        );
        return JsonSerializer.SerializeToUtf8Bytes(reply, ScriptCompilerJsonContext.Default.ScriptCompilerReply);
    }
}
