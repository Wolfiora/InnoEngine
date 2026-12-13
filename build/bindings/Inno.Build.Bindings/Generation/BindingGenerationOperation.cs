using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BGCS;
using BGCS.Core;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Bindings;

internal sealed class BindingGenerationOperation : IDisposable
{
    private readonly BindingDefinitionReader m_bindingDefinitionReader = new();
    private readonly BindingGenerationPublication.Factory m_bindingGenerationPublicationFactory = new();
    private readonly BuildArtifactReadLease.Source m_buildArtifactReadLeaseSource = new();
    private readonly BuildArtifactWriteLease.Source m_buildArtifactWriteLeaseSource = new();
    private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();
    private readonly HostBindingGeneration m_hostBindingGeneration = new();
    private readonly NativeBindingGenerationIdentity m_nativeBindingGenerationIdentity = new();
    private readonly TargetBindingGeneration m_targetBindingGeneration = new();
    private readonly FileLeaseSource m_leasesService = new();
    private readonly NativeBindingProfile m_profile;
    private readonly NativeBuildContext m_context;
    private readonly NativeBindingGenerationRequest m_request;
    private readonly List<FileLease> m_leases = [];
    private readonly List<IDisposable> m_reading = [];
    private readonly List<BindingGenerationPublication> m_publications = [];

    internal BindingGenerationOperation(
        NativeBuildContext context,
        NativeBindingGenerationRequest request,
        NativeBindingProfile profile
    ) {
        m_profile = profile;
        m_context = context;
        m_request = request;
    }

    /// <summary>
    /// Releases candidate outputs and generation leases after the complete batch has drained.
    /// </summary>
    public void Dispose()
    {
        List<Exception> failures = [];
        for (int index = m_reading.Count - 1; index >= 0; index--)
        {
            try
            {
                m_reading[index].Dispose();
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        for (int index = m_publications.Count - 1; index >= 0; index--)
        {
            try
            {
                m_publications[index].Dispose();
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        for (int index = m_leases.Count - 1; index >= 0; index--)
        {
            try
            {
                m_leases[index].Dispose();
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        if (failures.Count > 0)
        {
            throw new AggregateException("Binding batch cleanup failed after draining generation.", failures);
        }
    }

    internal async ValueTask<NativeBindingGenerationResult> ExecuteAsync(CancellationToken cancellationToken)
    {
        BindingGenerationConfiguration[] definitions = m_request.components.Select(component =>
            m_bindingDefinitionReader.Read(m_context, component, m_request, m_profile)).ToArray();
        string[] fingerprints = definitions.Select(definition => Compute(definition, m_context, cancellationToken)).ToArray();
        for (int index = 0; index < definitions.Length; index++)
        {
            if (m_request.expectedFingerprints.TryGetValue(definitions[index].component.nativeProject, out string? expected)
                && expected != fingerprints[index]
            ) {
                throw new InvalidOperationException("Binding inputs changed after their generation was selected.");
            }
        }
        m_buildCacheOwnerCatalog.Register(
            m_context.engineRoot,
            Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
            "bindings",
            BuildCacheArtifactRole.ImmutableArtifact,
            cancellationToken
        );
        // Batch leases are acquired in canonical path order. No partial closure is returned on failure.
        StringComparer paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (string path in definitions.Select(definition => Path.Combine(
            definition.component.GetNativeRoot(m_context.engineRoot),
            "obj",
            "bindings",
            "generation.lock"
        )).Order(paths)
        ) {
            m_leases.Add(await m_leasesService.AcquireAsync(path, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false));
        }
        if (m_request.outputMode == NativeBindingOutputMode.TargetArtifacts)
        {
            var cache = new BuildCachePublisher(
                Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                BuildCacheArtifactRole.ImmutableArtifact
            );
            m_leases.Add(await cache.AcquireUseAsync(cancellationToken).ConfigureAwait(false));
        }
        m_context.RecordBindingBatch();
        Verify(definitions, fingerprints, m_context.BeginInputVerification("binding-locks"), cancellationToken);
        var results = new Dictionary<string, NativeBindingGenerationDescriptor>(StringComparer.Ordinal);
        var protectedTargets = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < definitions.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BindingGenerationConfiguration definition = definitions[index];
            string fingerprint = fingerprints[index];
            string output = definition.GetOutputRoot(m_context);
            GenerationRequest loaded = definition.Load(m_context, cancellationToken);
            bool usesRuntimeImports = loaded.configuration.api.importMode != BindingImportMode.FunctionTable;
            if (m_request.outputMode == NativeBindingOutputMode.TargetArtifacts)
            {
                string destination = Path.Combine(output, fingerprint);
                try
                {
                    m_reading.Add(
                        await m_buildArtifactReadLeaseSource.AcquireAsync(
                            destination,
                            Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                            fingerprint,
                            ["Native", "Generated"],
                            m_context,
                            cancellationToken
                        ).ConfigureAwait(false)
                    );
                    protectedTargets.Add(destination);
                    if (!m_request.checkOnly)
                    {
                        results.Add(
                            definition.component.nativeProject,
                            m_targetBindingGeneration.Describe(
                                Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                                destination,
                                fingerprint,
                                usesRuntimeImports
                            )
                        );
                        continue;
                    }
                }
                catch (InvalidDataException)
                {
                    // Invalid output is repaired only after exclusive artifact ownership is acquired at commit.
                }
                BindingGenerationPublication publication = m_bindingGenerationPublicationFactory.CreateTarget(
                    Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                    destination,
                    cancellationToken
                );
                m_publications.Add(publication);
                m_targetBindingGeneration.Generate(m_context, definition, loaded, publication, fingerprint, cancellationToken);
                results.Add(
                    definition.component.nativeProject,
                    m_targetBindingGeneration.Describe(
                        Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                        destination,
                        fingerprint,
                        usesRuntimeImports
                    )
                );
            }
            else
            {
                BindingGenerationPublication publication = m_bindingGenerationPublicationFactory.CreateHost(
                    Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                    output,
                    definition.GetHostNativeRoot(m_context),
                    cancellationToken
                );
                m_publications.Add(publication);
                m_hostBindingGeneration.Generate(m_context, definition, loaded, publication, fingerprint, cancellationToken);
                results.Add(definition.component.nativeProject, new NativeBindingGenerationDescriptor
                {
                    fingerprint = fingerprint,
                    bindingsPath = Path.Combine(output, "Bindings.cs"),
                    usesRuntimeImports = usesRuntimeImports,
                    artifactDirectory = string.Empty,
                    artifactOwnerDirectory = string.Empty,
                    nativeDirectory = publication.nativeDestination ?? string.Empty
                });
            }
        }
        Verify(definitions, fingerprints, m_context.BeginInputVerification("binding-generation"), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (BindingGenerationPublication publication in m_publications)
        {
            if (!m_request.checkOnly)
            {
                if (m_request.outputMode == NativeBindingOutputMode.TargetArtifacts)
                {
                    using BuildArtifactWriteLease mutation = await m_buildArtifactWriteLeaseSource.AcquireAsync(
                        publication.managedDestination,
                        Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                        cancellationToken
                    ).ConfigureAwait(false);
                    publication.Commit();
                }
                else
                {
                    publication.Commit();
                }
            }
        }
        if (m_request.outputMode == NativeBindingOutputMode.TargetArtifacts)
        {
            foreach (NativeBindingGenerationDescriptor descriptor in results.Values)
            {
                string directory = descriptor.artifactDirectory;
                if (!protectedTargets.Contains(directory))
                {
                    m_reading.Add(
                        await m_buildArtifactReadLeaseSource.AcquireAsync(
                            directory,
                            Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                            descriptor.fingerprint,
                            ["Native", "Generated"],
                            m_context,
                            cancellationToken
                        ).ConfigureAwait(false)
                    );
                }
            }
        }
        else
        {
            // Mutable host sources stay protected by their generation owner until the consumer finishes.
            m_reading.AddRange(m_leases);
            m_leases.Clear();
        }
        if (m_request.outputMode == NativeBindingOutputMode.TargetArtifacts && !m_request.checkOnly)
        {
            var cache = new BuildCachePublisher(
                Path.Combine(m_context.engineRoot, "artifacts", "bindings"),
                BuildCacheArtifactRole.ImmutableArtifact
            );
            foreach (BindingGenerationConfiguration definition in definitions)
            {
                NativeBindingGenerationDescriptor generation = results[definition.component.nativeProject];
                cache.Record(
                    generation.artifactDirectory,
                    generation.artifactDirectory + ".read.lock",
                    [],
                    definition.component.id + "/" + m_request.targetID,
                    m_request.targetID,
                    cancellationToken
                );
            }
        }
        var result = new NativeBindingGenerationResult(results, m_reading);
        m_reading.Clear();
        return result;
    }

    private void Verify(
        IReadOnlyList<BindingGenerationConfiguration> definitions,
        IReadOnlyList<string> fingerprints,
        NativeBuildContext verification,
        CancellationToken cancellationToken
    ) {
        for (int index = 0; index < definitions.Count; index++)
        {
            BindingGenerationConfiguration current = m_bindingDefinitionReader.Read(
                verification,
                definitions[index].component,
                m_request,
                m_profile
            );
            if (Compute(current, verification, cancellationToken) != fingerprints[index])
            {
                throw new InvalidOperationException(
                    "Binding inputs changed during an ownership wait or generation; the candidate was not published."
                );
            }
        }
    }

    private string Compute(
        BindingGenerationConfiguration definition,
        NativeBuildContext context,
        CancellationToken cancellationToken
    ) {
        GenerationRequest loaded = definition.Load(context, cancellationToken);
        return m_nativeBindingGenerationIdentity.Compute(loaded, definition, context, cancellationToken);
    }
}
