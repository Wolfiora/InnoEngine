using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;

namespace Inno.Build.Toolchains;

/// <summary>
/// Publishes complete native products by source and toolchain identity under process-shared ownership.
/// </summary>
public sealed class NativeArtifactPublisher
{
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();
    private readonly BuildArtifactReadLease.Source m_buildArtifactReadLeaseSource = new();
    private readonly BuildArtifactWriteLease.Source m_buildArtifactWriteLeaseSource = new();
    private readonly BuildCacheOwnerCatalog m_buildCacheOwnerCatalog = new();
    private readonly NativeArtifact.Manifest m_nativeArtifactManifest = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeWorkspaceIdentity m_nativeWorkspaceIdentity = new();

    /// <summary>
    /// Reuses a validated product or builds an isolated candidate and publishes it after input stability checks.
    /// </summary>
    /// <param name="context">
    /// Checkout and configuration selected by build composition.
    /// </param>
    /// <param name="recipe">
    /// The frozen component, target, input inventory and ordered compiler recipe.
    /// </param>
    /// <param name="build">
    /// Producer receiving an identity-scoped context, private output directory and cancellation token.
    /// It must await all work and validate required outputs before returning.
    /// </param>
    /// <param name="describeOutputs">
    /// The producer's exact role inventory, or null for generic support payloads.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels ownership acquisition or candidate preparation before publication.
    /// </param>
    /// <returns>
    /// A complete native product with an exact, read-only output closure.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A component or target identifier is not a single path segment.
    /// </exception>
    /// <exception cref="IOException">
    /// An input, candidate or artifact cannot be read or published.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Inputs change during preparation or the producer returns no complete output.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Ownership acquisition or preparation is canceled; previous products remain installed.
    /// </exception>
    public async Task<NativeBuildProduct> PublishAsync(
        NativeBuildContext context,
        NativeBuildRecipe recipe,
        Func<NativeBuildContext, string, CancellationToken, Task> build,
        Func<NativeBuildContext, string, IReadOnlyList<NativeArtifact>>? describeOutputs = null,
        CancellationToken cancellationToken = default
    ) {
        var leases = new FileLeaseSource();
        var atomicFile = new AtomicFile();
        var directories = new ProcessDirectoryStore();
        var paths = new PathBoundary();
        var atomicDirectory = new AtomicDirectory();
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(build);
        cancellationToken.ThrowIfCancellationRequested();
        NativeComponentDescriptor owner = recipe.owner;
        NativeBindingGenerationDescriptor? bindingGeneration = owner.bindingDefinition is null
                                                               ? null
                                                               : context.RequireBindings(owner);
        if (bindingGeneration is not null)
        {
            recipe = recipe.WithBindingGeneration(context.engineRoot, bindingGeneration);
        }
        string component = recipe.component;
        string targetID = recipe.targetID;
        NativeInputSnapshot snapshot = context.inputState.CaptureInitial(recipe.inputs, cancellationToken);
        string fingerprint = m_nativeBuildFingerprint.Create(recipe.declarations, snapshot);
        string workspaceIdentity = m_nativeWorkspaceIdentity.Create(context, recipe, snapshot);
        NativeBuildContext scoped = context.WithIdentity(owner, targetID, workspaceIdentity);
        string intermediate = scoped.GetNativeBuildRoot(owner);
        string destination = Path.Combine(context.engineRoot, "artifacts", "native", component, targetID, fingerprint);
        var cache = new BuildCachePublisher(
            Path.Combine(context.engineRoot, "artifacts", "native"),
            BuildCacheArtifactRole.ImmutableArtifact
        );
        m_buildCacheOwnerCatalog.Register(
            context.engineRoot,
            Path.Combine(context.engineRoot, "artifacts", "native"),
            "native",
            cache.role,
            cancellationToken
        );
        using FileLease cacheUse = await cache.AcquireUseAsync(cancellationToken).ConfigureAwait(false);
        var workspaces = new BuildCachePublisher(
            Path.Combine(owner.GetToolchainRoot(context.engineRoot), "obj", "native"),
            BuildCacheArtifactRole.ReusableWorkspace
        );
        m_buildCacheOwnerCatalog.Register(
            context.engineRoot,
            Path.Combine(owner.GetToolchainRoot(context.engineRoot), "obj", "native"),
            "workspace:" + owner.toolchainProject,
            workspaces.role,
            cancellationToken
        );
        using FileLease workspaceUse = await workspaces.AcquireUseAsync(cancellationToken).ConfigureAwait(false);
        using FileLease ownership = await leases.AcquireAsync(
            intermediate + ".lock",
            Timeout.InfiniteTimeSpan,
            cancellationToken
        ).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (m_nativeBuildFingerprint.Create(
            context.BeginInputVerification("native-lock:" + component),
            recipe.declarations,
            recipe.inputs,
            cancellationToken
        ) != fingerprint
        ) {
            throw new InvalidOperationException($"Native inputs for '{component}' changed while waiting for ownership.");
        }
        workspaces.BeginWorkingDirectory(intermediate, intermediate + ".lock", targetID, cancellationToken);
        atomicFile.WriteAllBytes(
            Path.Combine(intermediate, "recipe.json"),
            JsonSerializer.SerializeToUtf8Bytes(new
            {
                component,
                targetID,
                context.configuration,
                workspaceIdentity,
                artifactFingerprint = fingerprint,
                recipe.owner.nativeProject,
                recipe.owner.toolchainProject,
                recipe.declarations,
                inputs = snapshot.entries.Select(static entry => new
                {
                    entry.logicalPath,
                    hash = Convert.ToHexStringLower(entry.hash)
                })
            })
        );
        BuildArtifactReadLease? cached = await m_buildArtifactReadLeaseSource.TryAcquireAsync(
            destination,
            Path.Combine(context.engineRoot, "artifacts", "native"),
            fingerprint,
            ["Outputs", "Metadata"],
            context,
            cancellationToken
        ).ConfigureAwait(false);
        if (cached is not null)
        {
            Record(cached);
            return new(
                component,
                targetID,
                fingerprint,
                destination,
                bindingGeneration,
                context.toolchain?.linkPlan.sharedLibraryExtension,
                cached
            );
        }
        if (Directory.Exists(destination))
        {
            Console.Error.WriteLine(
                $"Rejected incomplete or modified Native cache '{destination}'; it remains isolated from consumers until verified replacement succeeds."
            );
        }

        void Record(BuildArtifactReadLease reading)
        {
            try
            {
                cache.Record(
                    destination,
                    destination + ".read.lock",
                    bindingGeneration is { artifactDirectory.Length: > 0 } ? [bindingGeneration.artifactDirectory] : [],
                    component + "/" + targetID + "/" + context.configuration,
                    targetID,
                    cancellationToken
                );
            }
            catch
            {
                reading.Dispose();
                throw;
            }
        }

        using ProcessOwnedDirectory candidateOwner = await directories.CreateAsync(
            Path.Combine(context.engineRoot, "artifacts", "native"),
            cancellationToken
        ).ConfigureAwait(false);
        string staging = candidateOwner.directory;
        string output = Path.Combine(staging, "Outputs");
        Directory.CreateDirectory(output);
        try
        {
            IToolchainWorkspaceProvider execution = context.toolchain?.host.services.workspaces ?? new PhysicalToolchainWorkspaceProvider();
            using (ToolchainWorkingDirectory workspace = await execution.OpenAsync(
                intermediate,
                cancellationToken
            ).ConfigureAwait(false)
            ) {
                await build(
                    scoped.WithToolDirectory(workspace.toolPath).WithExecutionInputs(snapshot),
                    output,
                    cancellationToken
                ).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!paths.EnumerateFiles(output).Any())
            {
                throw new InvalidOperationException($"Native component '{component}' produced no output files.");
            }
            if (m_nativeBuildFingerprint.Create(
                context.BeginInputVerification("native-build:" + component),
                recipe.declarations,
                recipe.inputs,
                cancellationToken
            ) != fingerprint
            ) {
                throw new InvalidOperationException(
                    $"Native inputs for '{component}' changed during preparation; the candidate was not published."
                );
            }
            // Validate compiler workspace links before publishing the immutable candidate.
            workspaces.Record(
                intermediate,
                intermediate + ".lock",
                [],
                targetID + "/" + context.configuration,
                targetID,
                cancellationToken
            );
            m_nativeArtifactManifest.Write(
                staging,
                describeOutputs?.Invoke(scoped, output)
                ?? paths.EnumerateFiles(output)
                    .Select(file => new NativeArtifact(Path.GetRelativePath(output, file), file, NativeArtifactRole.SupportFile))
                    .ToArray()
            );
            m_buildArtifactManifest.Write(staging, fingerprint, ["Outputs", "Metadata"], context);
            cancellationToken.ThrowIfCancellationRequested();
            using (BuildArtifactWriteLease publication = await m_buildArtifactWriteLeaseSource.AcquireAsync(
                destination,
                Path.Combine(context.engineRoot, "artifacts", "native"),
                cancellationToken
            ).ConfigureAwait(false)
            ) {
                try
                {
                    atomicDirectory.Install(staging, destination);
                }
                catch (DirectoryCleanupException cleanupFailure)
                {
                    Console.Error.WriteLine(cleanupFailure.Message);
                }
            }
            BuildArtifactReadLease reading = await m_buildArtifactReadLeaseSource.TryAcquireAsync(
                destination,
                Path.Combine(context.engineRoot, "artifacts", "native"),
                fingerprint,
                ["Outputs", "Metadata"],
                context,
                cancellationToken
            ).ConfigureAwait(false)
                ?? throw new InvalidDataException("The published Native artifact changed before reading ownership was acquired.");
            Record(reading);
            return new(
                component,
                targetID,
                fingerprint,
                destination,
                bindingGeneration,
                context.toolchain?.linkPlan.sharedLibraryExtension,
                reading
            );
        }
        finally
        {
            candidateOwner.Dispose();
        }
    }
}
