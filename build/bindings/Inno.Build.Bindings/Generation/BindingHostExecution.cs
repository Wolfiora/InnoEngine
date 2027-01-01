using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BGCS;
using BGCS.Core;
using BGCS.Core.Artifacts;
using BGCS.Core.Hosting;
using Inno.Build.Toolchains;

namespace Inno.Build.Bindings;

internal sealed class BindingHostExecution
{
    private readonly BindingHostFactory m_bindingHostFactory = new();
    private readonly BindingNativeCompilation m_bindingNativeCompilation = new();

    internal void Generate(
        GenerationRequest request,
        NativeBindingProfile profile,
        NativeBuildContext context,
        string nativeOutput,
        string managedOutput,
        CancellationToken cancellationToken
    ) => GenerateAsync(request, profile, context, nativeOutput, managedOutput, cancellationToken).GetAwaiter().GetResult();

    private async Task GenerateAsync(
        GenerationRequest request,
        NativeBindingProfile profile,
        NativeBuildContext context,
        string nativeOutput,
        string managedOutput,
        CancellationToken cancellationToken
    ) {
        string engineRoot = context.engineRoot;
        await using BindingHost host = m_bindingHostFactory.CreateBuilder(profile, cancellationToken).Build();
        await using HostServices services = BindingHostFactory.CreateHostServices(engineRoot);
        GenerationResult result = await host.GenerateAsync(request, cancellationToken).ConfigureAwait(false);
        string logDirectory = Path.Combine(engineRoot, "artifacts", "logs", "bindings");
        Directory.CreateDirectory(logDirectory);
        string report = Path.Combine(logDirectory, $"{profile.targetID}-{Guid.NewGuid():N}.log");
        using (var writer = new StreamWriter(report))
        {
            foreach (BindingDiagnostic diagnostic in result.diagnostics)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteLine($"BGCS {diagnostic.severity} {diagnostic.code}: {diagnostic.message}");
                if (diagnostic.details is not null)
                {
                    writer.WriteLine(diagnostic.details);
                }
            }
            foreach (GenerationCacheStageResult stage in result.cacheStages)
            {
                writer.WriteLine($"BGCS cache {stage.targetId}/{stage.stage}: {stage.status}; {stage.reason}");
            }
        }
        if (!result.success)
        {
            throw new InvalidDataException(
                $"BGCS generation failed. See {report}. " + string.Join(
                    Environment.NewLine,
                    result.diagnostics
                        .Where(static diagnostic => (
                            diagnostic.severity is BindingDiagnosticSeverity.Error
                            or BindingDiagnosticSeverity.Critical
                        ))
                        .Take(3)
                        .Select(static diagnostic => diagnostic.code + ": " + diagnostic.message)
                )
            );
        }
        ImmutableArray<ArtifactDescriptor> artifacts = BindingArtifactManifest.Read(
            result.outputRoot,
            request.configuration.library.id,
            services.paths,
            cancellationToken
        );
        ArtifactDescriptor[] managed = artifacts
            .Where(static artifact => artifact.relativePath.EndsWith("/managed/Bindings.cs", StringComparison.Ordinal))
            .ToArray();
        if (managed.Length != 1)
        {
            throw new InvalidDataException("BGCS must publish exactly one selected target's managed Bindings.cs.");
        }
        NativeSourceManifest[] manifests = BindingArtifactManifest.ReadNativeSources(
            result.outputRoot,
            request.configuration.library.id,
            services.paths,
            cancellationToken
        ).ToArray();
        if (manifests.Length != 1)
        {
            throw new InvalidDataException("A component generation requires exactly one native source manifest.");
        }
        NativeSourceManifest manifest = manifests[0];
        HashSet<string> generatedRoots = manifest.inputRoots.Where(static root => root.kind == "generated")
            .Select(static root => root.id)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> nativePaths = manifest.sources.Concat(manifest.headers)
            .Select(static artifact => artifact.relativePath)
            .Concat(manifest.inputs.Where(input => generatedRoots.Contains(input.rootId)).Select(static input => input.relativePath))
            .ToHashSet(StringComparer.Ordinal);
        ArtifactDescriptor[] selectedArtifacts = artifacts.Where(artifact => nativePaths.Contains(artifact.relativePath)).ToArray();
        if (selectedArtifacts.Length != nativePaths.Count)
        {
            throw new InvalidDataException("Every generated native input must belong to the SDK's verified publication.");
        }
        Directory.CreateDirectory(managedOutput);
        Directory.CreateDirectory(nativeOutput);
        foreach (ArtifactDescriptor artifact in selectedArtifacts.Append(managed[0]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = artifact == managed[0]
                                 ? Path.Combine(managedOutput, "Bindings.cs")
                                 : Path.Combine(nativeOutput, artifact.relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(result.outputRoot, artifact.relativePath), destination, overwrite: false);
        }
        m_bindingNativeCompilation.Write(
            manifest,
            result,
            request,
            engineRoot,
            nativeOutput,
            context.toolchain?.compilerInputs,
            cancellationToken
        );
    }
}
